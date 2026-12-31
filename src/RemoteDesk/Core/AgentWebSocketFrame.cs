using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RemoteDesk;

internal enum AgentWebSocketOpcode : byte
{
    Continuation = 0x0,
    Text = 0x1,
    Binary = 0x2,
    Close = 0x8,
    Ping = 0x9,
    Pong = 0xA,
}

internal sealed record AgentWebSocketMessage(
    AgentWebSocketOpcode Opcode,
    byte[] Payload);

/// <summary>
/// Minimal RFC 6455 WebSocket upgrade and frame codec over raw TCP `Stream`
/// so `AgentPeerServer` supports cross-platform WebSockets on Windows and Linux
/// without `HttpListener` URL ACL restrictions.
/// </summary>
internal static class AgentWebSocketFrame
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    public const int DefaultMaxMessageBytes = 256 * 1024; // 256 KiB

    public static string ComputeAcceptKey(string secWebSocketKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secWebSocketKey);
        var combined = secWebSocketKey.Trim() + WebSocketGuid;
        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(combined));
        return Convert.ToBase64String(hash);
    }

    public static bool TryValidateUpgradeHeaders(
        IReadOnlyDictionary<string, string> headers,
        out string secWebSocketKey)
    {
        secWebSocketKey = "";
        if (!headers.TryGetValue("Upgrade", out var upgrade) ||
            !upgrade.Contains("websocket", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!headers.TryGetValue("Connection", out var connection) ||
            !connection.Contains("upgrade", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!headers.TryGetValue("Sec-WebSocket-Key", out var key) ||
            string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (headers.TryGetValue("Sec-WebSocket-Version", out var version) &&
            !string.Equals(version.Trim(), "13", StringComparison.Ordinal))
        {
            return false;
        }

        secWebSocketKey = key.Trim();
        return true;
    }

    public static async Task WriteUpgradeResponseAsync(Stream stream, string secWebSocketKey, CancellationToken ct)
    {
        var accept = ComputeAcceptKey(secWebSocketKey);
        var response = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n");
        await stream.WriteAsync(response, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one complete WebSocket message (reassembling fragmented data frames).
    /// Returns null on clean EOF before a frame header starts.
    /// </summary>
    public static async Task<AgentWebSocketMessage?> ReadMessageAsync(
        Stream stream,
        bool requireMasked,
        int maxMessageBytes = DefaultMaxMessageBytes,
        CancellationToken ct = default)
    {
        AgentWebSocketOpcode? fragmentedOpcode = null;
        MemoryStream? fragmentedBuffer = null;

        try
        {
            while (true)
            {
                var header = new byte[2];
                var firstRead = await ReadExactOrEofAsync(stream, header, ct).ConfigureAwait(false);
                if (!firstRead)
                    return null;

                var fin = (header[0] & 0x80) != 0;
                var opcode = (AgentWebSocketOpcode)(header[0] & 0x0F);
                var masked = (header[1] & 0x80) != 0;
                ulong payloadLen = (ulong)(header[1] & 0x7F);

                if (requireMasked && !masked)
                    throw new InvalidDataException("RFC 6455 client frame MUST be masked.");

                if (payloadLen == 126)
                {
                    var ext = new byte[2];
                    if (!await ReadExactOrEofAsync(stream, ext, ct).ConfigureAwait(false))
                        return null;
                    payloadLen = BinaryPrimitives.ReadUInt16BigEndian(ext);
                }
                else if (payloadLen == 127)
                {
                    var ext = new byte[8];
                    if (!await ReadExactOrEofAsync(stream, ext, ct).ConfigureAwait(false))
                        return null;
                    payloadLen = BinaryPrimitives.ReadUInt64BigEndian(ext);
                }

                if (payloadLen > (ulong)maxMessageBytes)
                    throw new InvalidDataException($"WebSocket frame exceeds limit ({maxMessageBytes} bytes).");

                var maskKey = new byte[4];
                if (masked && !await ReadExactOrEofAsync(stream, maskKey, ct).ConfigureAwait(false))
                    return null;

                var payload = payloadLen > 0 ? new byte[(int)payloadLen] : [];
                if (payload.Length > 0 && !await ReadExactOrEofAsync(stream, payload, ct).ConfigureAwait(false))
                    return null;

                if (masked)
                {
                    for (var i = 0; i < payload.Length; i++)
                        payload[i] ^= maskKey[i & 3];
                }

                // Control frames (Close, Ping, Pong) are never fragmented and may appear mid-stream.
                if ((byte)opcode >= 0x8)
                    return new AgentWebSocketMessage(opcode, payload);

                if (opcode == AgentWebSocketOpcode.Continuation)
                {
                    if (fragmentedBuffer is null || fragmentedOpcode is null)
                        throw new InvalidDataException("Unexpected WebSocket continuation frame.");

                    if (fragmentedBuffer.Length + payload.Length > maxMessageBytes)
                        throw new InvalidDataException($"Fragmented WebSocket message exceeds limit ({maxMessageBytes} bytes).");

                    fragmentedBuffer.Write(payload, 0, payload.Length);
                    if (fin)
                        return new AgentWebSocketMessage(fragmentedOpcode.Value, fragmentedBuffer.ToArray());
                    continue;
                }

                if (fin)
                    return new AgentWebSocketMessage(opcode, payload);

                fragmentedOpcode = opcode;
                fragmentedBuffer ??= new MemoryStream(payload.Length);
                fragmentedBuffer.Write(payload, 0, payload.Length);
            }
        }
        finally
        {
            fragmentedBuffer?.Dispose();
        }
    }

    public static async Task WriteFrameAsync(
        Stream stream,
        SemaphoreSlim writeLock,
        AgentWebSocketOpcode opcode,
        ReadOnlyMemory<byte> payload,
        bool mask = false,
        CancellationToken ct = default)
    {
        var frame = BuildFrame(opcode, payload.Span, mask);
        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private static byte[] BuildFrame(AgentWebSocketOpcode opcode, ReadOnlySpan<byte> payload, bool mask)
    {
        var len = payload.Length;
        var headerLen = 2 + (len > ushort.MaxValue ? 8 : len >= 126 ? 2 : 0) + (mask ? 4 : 0);
        var frame = new byte[headerLen + len];

        frame[0] = (byte)(0x80 | ((byte)opcode & 0x0F));
        var offset = 2;
        if (len < 126)
        {
            frame[1] = (byte)(len | (mask ? 0x80 : 0));
        }
        else if (len <= ushort.MaxValue)
        {
            frame[1] = (byte)(126 | (mask ? 0x80 : 0));
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), (ushort)len);
            offset = 4;
        }
        else
        {
            frame[1] = (byte)(127 | (mask ? 0x80 : 0));
            BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(2, 8), (ulong)len);
            offset = 10;
        }

        if (mask)
        {
            var maskKey = frame.AsSpan(offset, 4);
            RandomNumberGenerator.Fill(maskKey);
            offset += 4;
            for (var i = 0; i < len; i++)
                frame[offset + i] = (byte)(payload[i] ^ maskKey[i & 3]);
        }
        else if (len > 0)
        {
            payload.CopyTo(frame.AsSpan(offset));
        }

        return frame;
    }

    public static Task WriteTextAsync(
        Stream stream,
        SemaphoreSlim writeLock,
        string text,
        CancellationToken ct = default) =>
        WriteFrameAsync(stream, writeLock, AgentWebSocketOpcode.Text, Encoding.UTF8.GetBytes(text), mask: false, ct);

    public static Task WritePongAsync(
        Stream stream,
        SemaphoreSlim writeLock,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct = default) =>
        WriteFrameAsync(stream, writeLock, AgentWebSocketOpcode.Pong, payload, mask: false, ct);

    public static Task WriteCloseAsync(
        Stream stream,
        SemaphoreSlim writeLock,
        ushort statusCode = 1000,
        CancellationToken ct = default)
    {
        var payload = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(payload, statusCode);
        return WriteFrameAsync(stream, writeLock, AgentWebSocketOpcode.Close, payload, mask: false, ct);
    }

    private static async Task<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}

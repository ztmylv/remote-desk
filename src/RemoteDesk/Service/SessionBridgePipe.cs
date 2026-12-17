#nullable enable
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk;

internal sealed record SessionBridgeRequest(
    string Command,
    string? PayloadJson = null);

internal sealed record SessionBridgeResponse(
    bool Ok,
    string? PayloadJson = null,
    string? Error = null);

internal static class SessionBridgePipe
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan BridgeIoTimeout = TimeSpan.FromSeconds(5);

    // Only a failure before connecting is safe to retry by launching another bridge.
    internal static async Task<SessionBridgeResponse?> TrySendAsync(string pipeName, SessionBridgeRequest request, CancellationToken ct)
    {
        bool connected = false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            int connectMs = request.Command is "display_get" or "privacy_set" ? 1800 : 900;
            await pipe.ConnectAsync(connectMs, ct).ConfigureAwait(false);
            connected = true;

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ioCts.CancelAfter(BridgeIoTimeout);

            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

            var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, JsonOptions) + "\n");
            await pipe.WriteAsync(line, ioCts.Token).ConfigureAwait(false);
            var raw = await reader.ReadLineAsync(ioCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw))
                return new SessionBridgeResponse(false, Error: "交互桥接未返回有效响应。");

            return JsonSerializer.Deserialize<SessionBridgeResponse>(raw, JsonOptions)
                ?? new SessionBridgeResponse(false, Error: "无法解析交互桥接响应。");
        }
        catch (JsonException)
        {
            return new SessionBridgeResponse(false, Error: "交互桥接返回了无效的 JSON 数据。");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            return connected
                ? new SessionBridgeResponse(false, Error: "未收到被控端桌面响应，操作结果待确认。")
                : null;
        }
    }
}

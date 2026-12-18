using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RemoteDesk;

internal static class BridgeChecks
{
    public static async Task RunAsync()
    {
        // Never connect to the installed service or change the user's curtain.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        await CheckPinReplyAsync(ct);
        var name = Guid.NewGuid().ToString("N");
        var query = SessionBridgePipe.TrySendAsync(name, new("display_get"), ct);
        await Task.Delay(1200, ct);
        bool lateStartFailed = query.IsCompleted;
        if (!lateStartFailed)
        {
            using var server = CreateServer(name);
            await ReceiveAsync(server, "display_get", ct);
            await server.WriteAsync("{\"ok\":true}\n"u8.ToArray(), ct);
            server.Close();
            lateStartFailed = (await query)?.Ok != true;
        }

        using var active = CreateServer(name);
        var toggle = SessionBridgePipe.TrySendAsync(name, new("privacy_set", "{\"enabled\":true}"), ct);
        await ReceiveAsync(active, "privacy_set", ct);
        await active.WriteAsync("{\"ok\":true}\n"u8.ToArray(), ct);
        // A full response line is sufficient even if the server hasn't closed.
        var received = await Task.WhenAny(toggle, Task.Delay(1500, ct)) == toggle;
        active.Close();
        if ((await toggle)?.Ok != true || !received || lateStartFailed)
            throw new Exception($"Bridge failed: late start={lateStartFailed}, waited for EOF={!received}");

        using var stalled = CreateServer(name);
        var lostReply = SessionBridgePipe.TrySendAsync(name, new("privacy_set", "{\"enabled\":false}"), ct);
        await ReceiveAsync(stalled, "privacy_set", ct);
        if (await lostReply is not { Ok: false })
            throw new Exception("A sent command with a lost reply must not be eligible for replay.");
        stalled.Close();

        using var bulk = CreateServer(name);
        string payload = new('x', 256 * 1024);
        var transfer = SessionBridgePipe.TrySendAsync(name, new("clipboard_set", payload), ct);
        await ReceiveAsync(bulk, "clipboard_set", ct);
        await bulk.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { ok = true, payloadJson = payload }), ct);
        await bulk.WriteAsync("\n"u8.ToArray(), ct);
        if ((await transfer)?.PayloadJson != payload)
            throw new Exception("Multi-buffer bridge response was truncated.");
        Console.WriteLine("PASS bridge startup, response framing and lost privacy acknowledgement");
    }

    private static async Task CheckPinReplyAsync(CancellationToken ct)
    {
        foreach (bool reply in new[] { true, false })
        {
            var name = Guid.NewGuid().ToString("N");
            using var server = CreateServer(name);
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var receive = ReceiveAsync(server, "submit_local_pin", ct);
            await client.ConnectAsync(ct);
            var result = JsonLinePipe.ExchangeAsync(client, "{\"command\":\"submit_local_pin\"}", ct);
            await receive;
            if (reply)
            {
                await server.WriteAsync("{\"ok\":"u8.ToArray(), ct);
                await server.WriteAsync("true}\r\n"u8.ToArray(), ct);
                if (await result.WaitAsync(TimeSpan.FromSeconds(2), ct) != "{\"ok\":true}")
                    throw new Exception("Expected one complete PIN response without waiting for EOF.");
            }
            else
            {
                server.Close();
                if (await result != null)
                    throw new Exception("A disconnected pipe must not confirm PIN submission.");
            }
        }
        Console.WriteLine("PASS PIN response framing and disconnect");
    }

    private static NamedPipeServerStream CreateServer(string name) =>
        new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    private static async Task ReceiveAsync(NamedPipeServerStream server, string command, CancellationToken ct)
    {
        await server.WaitForConnectionAsync(ct);
        using var reader = new StreamReader(server, leaveOpen: true);
        using var request = JsonDocument.Parse(await reader.ReadLineAsync(ct));
        if (request.RootElement.GetProperty("command").GetString() != command)
            throw new Exception("Unexpected bridge command.");
    }
}

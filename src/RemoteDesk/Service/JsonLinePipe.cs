#nullable enable
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk;

internal static class JsonLinePipe
{
    // Both Windows services reply with one line. Do not wait for EOF or flush a
    // StreamWriter after the peer has already closed its end of the pipe.
    internal static async Task<string?> ExchangeAsync(PipeStream pipe, string requestJson, CancellationToken ct)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(requestJson + "\n"), ct).ConfigureAwait(false);
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return await reader.ReadLineAsync(ct).ConfigureAwait(false);
    }
}

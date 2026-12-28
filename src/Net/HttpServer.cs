using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace Hcr2Server.Net;

// the java part of the game asks a web server for promotions and purchase checks.
// both always get the same answer, so this is only as much http as needed for that.
public sealed partial class HttpServer(X509Certificate2 certificate, Log log)
{
    private const int MaxRequestSize = 1024 * 1024;

    public Task RunAsync(string host, int port, CancellationToken ct) =>
        Listener.RunAsync("http", host, port, log, (socket, _) => ServeAsync(socket, ct), ct);

    private async Task ServeAsync(Socket socket, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await using var stream = await Tls.OpenStreamAsync(socket, certificate, timeout.Token);

        var request = await ReadRequestAsync(stream, timeout.Token);
        if (request is null) return;
        var requestLine = request.Split("\r\n", 2)[0];
        var path = requestLine.Split(' ', '?').ElementAtOrDefault(1);
        var (status, body) = path switch
        {
            "/api/get_promotions" => ("200 OK", "[]"),
            "/api/validate/android" => ("200 OK", "{}"),
            _ => ("404 Not Found", "{}"),
        };
        log.Info($"http {requestLine} -> {status}");

        var response = $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        if (!requestLine.StartsWith("HEAD ")) response += body;
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
        await stream.FlushAsync(timeout.Token);
    }

    // the body isn't used, but it has to be read before closing or the client misses the answer
    private static async Task<string?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new byte[4096];
        while (text.Length < MaxRequestSize)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) return null;
            text.Append(Encoding.Latin1.GetString(buffer, 0, read));

            var request = text.ToString();
            var headerEnd = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0) continue;
            var headers = request[..headerEnd];
            var complete = headers.Contains("chunked", StringComparison.OrdinalIgnoreCase)
                ? request.EndsWith("0\r\n\r\n")
                : request.Length - headerEnd - 4 >= BodyLength(headers);
            if (complete) return request;
        }
        return null;
    }

    private static int BodyLength(string headers) =>
        int.TryParse(ContentLength().Match(headers).Groups[1].Value, out var length) ? length : 0;

    [GeneratedRegex(@"^Content-Length:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ContentLength();
}

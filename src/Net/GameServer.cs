using System.Security.Cryptography.X509Certificates;
using Hcr2Server.Protocol;

namespace Hcr2Server.Net;

public sealed class GameServer(RequestHandler handler, X509Certificate2 certificate, Log log)
{
    public Task RunAsync(string host, int port, CancellationToken ct) =>
        Listener.RunAsync("game", host, port, log, async (socket, id) =>
        {
            log.Info($"#{id} connected from {socket.RemoteEndPoint}");
            try
            {
                await using var stream = await Tls.OpenStreamAsync(socket, certificate, ct);
                var connection = new Connection(id, stream, log);
                while (await connection.ReadAsync(ct) is { } message)
                    await connection.SendAsync(handler.Handle(connection, message), ct);
            }
            finally
            {
                log.Info($"#{id} disconnected");
            }
        }, ct);
}

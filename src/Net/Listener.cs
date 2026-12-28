using System.Net;
using System.Net.Sockets;

namespace Hcr2Server.Net;

public static class Listener
{
    public static async Task RunAsync(string name, string host, int port, Log log, Func<Socket, int, Task> serve, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Parse(host), port);
        listener.Start();
        log.Info($"{name} listening on {host}:{port}");
        for (var id = 1; ; id++)
        {
            var socket = await listener.AcceptSocketAsync(ct);
            _ = ServeAsync(name, socket, id, log, serve);
        }
    }

    private static async Task ServeAsync(string name, Socket socket, int id, Log log, Func<Socket, int, Task> serve)
    {
        using (socket)
        {
            try
            {
                await serve(socket, id);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
            {
                // player lost the connection or closed the game
            }
            catch (Exception e)
            {
                log.Warn($"{name} #{id} {e.GetType().Name}: {e.Message}");
            }
        }
    }
}

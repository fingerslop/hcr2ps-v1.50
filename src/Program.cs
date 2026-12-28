using System.Runtime.InteropServices;
using Hcr2Server;
using Hcr2Server.Game;
using Hcr2Server.Net;
using Hcr2Server.Protocol;

var config = ServerConfig.Load(args.Length > 0 ? args[0] : "config.json");
using var log = new Log(config.LogDir, config.LogPackets);

var db = new Database(Path.Combine(config.DataDir, "hcr2.db"));
var ghosts = new Ghosts(db, log);
ghosts.LoadBots(Path.Combine(config.DataDir, "cups"));

using var certificate = Tls.LoadOrCreateCertificate(Path.Combine(config.DataDir, "server.pfx"));
var handler = new RequestHandler(db, ghosts, new Season(config.Season), log);

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, s => { s.Cancel = true; stop.Cancel(); });

log.Info($"{db.CountPlayers()} players in the database");
try
{
    // these only return when something is wrong, a port in use for example
    await await Task.WhenAny(
        new GameServer(handler, certificate, log).RunAsync(config.BindHost, config.GamePort, stop.Token),
        new HttpServer(certificate, log).RunAsync(config.BindHost, config.HttpPort, stop.Token),
        new ChatServer(db, log).RunAsync(config.BindHost, config.ChatPort, stop.Token));
}
catch (OperationCanceledException)
{
    log.Info("bye");
}
catch (Exception e)
{
    log.Error(e.Message);
    return 1;
}
return 0;

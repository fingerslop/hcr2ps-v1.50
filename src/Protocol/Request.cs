using Hcr2Server.Net;

namespace Hcr2Server.Protocol;

public sealed class Request(Connection connection, ProtoMessage body, string playerId)
{
    public Connection Connection => connection;
    public ProtoMessage Body => body;
    public string PlayerId => playerId;
    public RequestType Type { get; } = (RequestType)body.Int(1);

    // replies don't have a type, the game matches them by the message number (3)
    public ProtoMessage Reply { get; } = new ProtoMessage()
        .Set(2, 1)
        .Set(3, body.Int(3))
        .Set(4, body.Int(4))
        .Set(57, RequestHandler.ContentVersion);
}

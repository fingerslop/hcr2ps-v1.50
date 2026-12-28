using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Hcr2Server.Net;

// team chat. the game uses a normal xmpp library, so this is a tiny xmpp server.
// you log in with the player id and join the room <team id>@conference.<host>
public sealed class ChatServer(Database db, Log log)
{
    private const int MaxStanzaSize = 64 * 1024;
    private const int HistorySize = 30;

    private const string Muc = "http://jabber.org/protocol/muc";
    private const string Member = "<item affiliation='member' role='participant'/>";

    private sealed class Client(int id, Stream stream)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);

        public int Id => id;
        public string PlayerId = "";
        public string Host = "localhost";
        public string Jid = "";
        public string Room = "";
        public string Nick = "";

        public async Task SendAsync(string xml)
        {
            await _sending.WaitAsync();
            try
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(xml));
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // gone, the read loop cleans up
            }
            finally
            {
                _sending.Release();
            }
        }
    }

    private readonly List<Client> _clients = [];

    public Task RunAsync(string host, int port, CancellationToken ct) =>
        Listener.RunAsync("chat", host, port, log, (socket, id) => ServeAsync(socket, id, ct), ct);

    private async Task ServeAsync(Socket socket, int id, CancellationToken ct)
    {
        await using var stream = new NetworkStream(socket);
        var client = new Client(id, stream);
        lock (_clients) _clients.Add(client);
        try
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[4096];
            var chars = new char[bytes.Length + 1];
            var pending = "";
            while (pending.Length < MaxStanzaSize)
            {
                var read = await stream.ReadAsync(bytes, ct);
                if (read == 0) break;
                pending += new string(chars, 0, decoder.GetChars(bytes, 0, read, chars, 0));
                while (TakeStanza(ref pending) is { } stanza)
                {
                    log.Packet($"chat #{id} > {stanza}");
                    await HandleAsync(client, stanza);
                }
            }
        }
        finally
        {
            lock (_clients) _clients.Remove(client);
        }
    }

    // cuts the next complete tag out of the buffer. <stream:stream> is never closed, so take it as it is
    private static string? TakeStanza(ref string buffer)
    {
        var start = buffer.IndexOf('<');
        if (start >= 0 && buffer.AsSpan(start).StartsWith("<?"))
        {
            var end = buffer.IndexOf("?>", start, StringComparison.Ordinal);
            if (end < 0) return null;
            start = buffer.IndexOf('<', end);
        }
        if (start < 0) return null;

        var depth = 0;
        for (var tag = start; tag >= 0;)
        {
            var end = buffer.IndexOf('>', tag);
            if (end < 0) return null;
            if (buffer[tag + 1] == '/') depth--;
            else if (buffer[end - 1] != '/') depth++;

            if (depth <= 0 || buffer.AsSpan(tag).StartsWith("<stream:stream"))
            {
                var stanza = buffer[start..(end + 1)];
                buffer = buffer[(end + 1)..];
                return stanza;
            }
            tag = buffer.IndexOf('<', end);
        }
        return null;
    }

    private async Task HandleAsync(Client client, string stanza)
    {
        if (stanza.StartsWith("<stream:stream"))
        {
            await OpenStreamAsync(client, Parse(stanza.TrimEnd('>', '/') + "/>"));
            return;
        }
        if (stanza.StartsWith("</"))
        {
            await client.SendAsync("</stream:stream>");
            return;
        }

        var xml = Parse(stanza);
        switch (xml.Name.LocalName)
        {
            case "auth": await LogInAsync(client, xml); break;
            case "iq": await AnswerQueryAsync(client, xml); break;
            case "presence": await JoinRoomAsync(client, xml); break;
            case "message": await SendToRoomAsync(client, xml); break;
        }
    }

    private static XElement Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XElement.Load(reader);
    }

    private static async Task OpenStreamAsync(Client client, XElement stream)
    {
        client.Host = Attribute(stream, "to") is { Length: > 0 } to ? to : client.Host;
        var features = client.PlayerId.Length == 0
            ? "<mechanisms xmlns='urn:ietf:params:xml:ns:xmpp-sasl'><mechanism>PLAIN</mechanism></mechanisms>"
            : "<bind xmlns='urn:ietf:params:xml:ns:xmpp-bind'/><session xmlns='urn:ietf:params:xml:ns:xmpp-session'><optional/></session>";
        await client.SendAsync(
            "<?xml version='1.0'?><stream:stream xmlns='jabber:client' xmlns:stream='http://etherx.jabber.org/streams' " +
            $"id='c{client.Id}' from='{Escape(client.Host)}' version='1.0' xml:lang='en'>" +
            $"<stream:features>{features}</stream:features>");
    }

    // base64 of "\0user\0password", the game sends the player id as both
    private async Task LogInAsync(Client client, XElement auth)
    {
        var login = Encoding.UTF8.GetString(Convert.FromBase64String(auth.Value.Trim())).Split('\0');
        client.PlayerId = login.ElementAtOrDefault(1) ?? "";
        log.Info($"chat #{client.Id} login {client.PlayerId}");
        await client.SendAsync(client.PlayerId.Length > 0
            ? "<success xmlns='urn:ietf:params:xml:ns:xmpp-sasl'/>"
            : "<failure xmlns='urn:ietf:params:xml:ns:xmpp-sasl'><not-authorized/></failure>");
    }

    private static async Task AnswerQueryAsync(Client client, XElement iq)
    {
        if (Attribute(iq, "type") is not ("get" or "set")) return;

        var id = Escape(Attribute(iq, "id"));
        var to = Attribute(iq, "to");
        var query = iq.Elements().FirstOrDefault();
        if (query?.Name.LocalName == "bind")
        {
            var resource = query.Elements().FirstOrDefault()?.Value is { Length: > 0 } r ? r : "game";
            client.Jid = $"{client.PlayerId}@{client.Host}/{resource}";
            await client.SendAsync($"<iq type='result' id='{id}'><bind xmlns='urn:ietf:params:xml:ns:xmpp-bind'><jid>{Escape(client.Jid)}</jid></bind></iq>");
            return;
        }

        var answer = query?.Name.NamespaceName switch
        {
            "http://jabber.org/protocol/disco#info" when to.Contains("@conference.") =>
                "<query xmlns='http://jabber.org/protocol/disco#info'><identity category='conference' type='text' name='Team chat'/>" +
                $"<feature var='{Muc}'/><feature var='muc_public'/><feature var='muc_open'/><feature var='muc_persistent'/></query>",
            "http://jabber.org/protocol/disco#info" =>
                "<query xmlns='http://jabber.org/protocol/disco#info'><identity category='server' type='im' name='chat'/>" +
                $"<feature var='{Muc}'/></query>",
            "http://jabber.org/protocol/disco#items" => "<query xmlns='http://jabber.org/protocol/disco#items'/>",
            "vcard-temp" => "<vCard xmlns='vcard-temp'/>",
            _ => "",
        };
        var from = to.Length > 0 ? to : client.Host;
        await client.SendAsync($"<iq type='result' id='{id}' from='{Escape(from)}' to='{Escape(client.Jid)}'>{answer}</iq>");
    }

    private async Task JoinRoomAsync(Client client, XElement presence)
    {
        // <team>@conference.<host>/<nick>, anything else is just "i'm online"
        var to = Attribute(presence, "to").Split('/', 2);
        if (to.Length < 2 || !to[0].Contains("@conference.")) return;
        var (room, nick) = (to[0], to[1]);

        if (Attribute(presence, "type") == "unavailable")
        {
            client.Room = "";
            return;
        }
        if (SameId(client.Room, room)) return;

        var teamId = OwnTeam(client, room);
        if (teamId is null)
        {
            log.Info($"chat #{client.Id} {client.PlayerId} is not in the team of {room}");
            await client.SendAsync(
                $"<presence from='{Escape($"{room}/{nick}")}' to='{Escape(client.Jid)}' type='error'><x xmlns='{Muc}'/>" +
                "<error type='auth'><not-authorized xmlns='urn:ietf:params:xml:ns:xmpp-stanzas'/></error></presence>");
            return;
        }

        client.Nick = nick;
        client.Room = room;
        var others = ClientsIn(room).Where(c => c != client).ToList();

        // 110 = this is you, 201 = you opened the room
        var status = "<status code='110'/>" + (others.Count == 0 ? "<status code='201'/>" : "");
        await client.SendAsync(Presence(room, nick, client.Jid, status));
        foreach (var other in others)
        {
            await other.SendAsync(Presence(room, nick, other.Jid));
            await client.SendAsync(Presence(room, other.Nick, client.Jid));
        }
        foreach (var m in db.LoadChat(teamId, HistorySize))
        {
            var time = DateTimeOffset.FromUnixTimeSeconds(m.Time).ToString("yyyy-MM-ddTHH:mm:ssZ");
            await client.SendAsync(Message(room, m.SenderId, client.Jid, $"{m.SenderId}_{m.Time}", m.Text,
                $"<delay xmlns='urn:xmpp:delay' from='{Escape(room)}' stamp='{time}'/>"));
        }
    }

    private async Task SendToRoomAsync(Client client, XElement message)
    {
        var room = Attribute(message, "to").Split('/')[0];
        var text = message.Elements().FirstOrDefault(e => e.Name.LocalName == "body")?.Value;
        if (text is null || OwnTeam(client, room) is not { } teamId) return;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        db.AddChatMessage(teamId, client.PlayerId, text, now);

        // the game shows every id only once, and all messages without one count as the same.
        // keep the sender's id, or they see their own message twice.
        var id = Attribute(message, "id") is { Length: > 0 } own ? own : $"{client.PlayerId}_{now}";
        var nick = client.Nick.Length > 0 ? client.Nick : client.PlayerId;
        foreach (var other in ClientsIn(room))
            await other.SendAsync(Message(room, nick, other.Jid, id, text));
    }

    // rooms are named after the team id, but in lowercase
    private string? OwnTeam(Client client, string room)
    {
        var teamId = db.LoadMembership(client.PlayerId)?.TeamId;
        return teamId is not null && SameId(room.Split('@')[0], teamId) ? teamId : null;
    }

    private List<Client> ClientsIn(string room)
    {
        lock (_clients) return _clients.Where(c => SameId(c.Room, room)).ToList();
    }

    private static bool SameId(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string Presence(string room, string nick, string to, string status = "") =>
        $"<presence from='{Escape($"{room}/{nick}")}' to='{Escape(to)}'><x xmlns='{Muc}#user'>{Member}{status}</x></presence>";

    private static string Message(string room, string nick, string to, string id, string text, string extra = "") =>
        $"<message from='{Escape($"{room}/{nick}")}' to='{Escape(to)}' id='{Escape(id)}' type='groupchat'><body>{Escape(text)}</body>{extra}</message>";

    private static string Attribute(XElement element, string name) => element.Attribute(name)?.Value ?? "";

    private static string Escape(string text) => SecurityElement.Escape(text);
}

using Hcr2Server.Game;
using Microsoft.Data.Sqlite;

namespace Hcr2Server;

public sealed record Replay(string Id, string PlayerId, string Vehicle, string Level, float Time, float Distance, int FinishStatus, string SeasonId, byte[] Data);
public sealed record Run(string PlayerId, string ReplayId, string Vehicle, float Time, float Distance, int FinishStatus, string SeasonId);
public sealed record FinishedRun(string ReplayId, string PlayerId, string LevelId);
public sealed record ChatMessage(string SenderId, string Text, long Time);
public sealed record Membership(string TeamId, string PlayerId, bool IsAdmin);
public sealed record TeamChest(long Start, long Ready);

public sealed record Team(string Id, string Name, string OwnerId)
{
    public string Icon { get; init; } = "";
    public string Badge { get; init; } = "";
    public long IconHue { get; init; }
    public string Country { get; init; } = "us";
    public string Description { get; init; } = "";
    public long Privacy { get; init; } // 0 = anyone can join
    public string JoinToken { get; init; } = "";
    public long RequiredRank { get; init; }
    public long RequiredVehicles { get; init; }
    public long RequiredGaragePower { get; init; }
    public long Created { get; init; }
}

public sealed class Database
{
    private readonly string _connectionString;

    public Database(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = $"Data Source={path};Default Timeout=5";
        Execute("""
            PRAGMA journal_mode = WAL;

            CREATE TABLE IF NOT EXISTS players (
                id      TEXT PRIMARY KEY,
                name    TEXT NOT NULL,
                coins   INTEGER NOT NULL,
                gems    INTEGER NOT NULL,
                save    BLOB NOT NULL,
                updated INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS replays (
                id            TEXT PRIMARY KEY,
                player_id     TEXT NOT NULL,
                vehicle       TEXT NOT NULL,
                level         TEXT NOT NULL,
                time          REAL NOT NULL,
                distance      REAL NOT NULL,
                finish_status INTEGER NOT NULL,
                season        TEXT NOT NULL,
                data          BLOB NOT NULL,
                created       INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS replays_by_level ON replays(level, created DESC);

            CREATE TABLE IF NOT EXISTS season_sync (
                player_id TEXT PRIMARY KEY,
                uploaded  REAL NOT NULL,
                sent      REAL NOT NULL
            );

            CREATE TABLE IF NOT EXISTS teams (
                id                    TEXT PRIMARY KEY,
                name                  TEXT NOT NULL,
                owner_id              TEXT NOT NULL,
                icon                  TEXT NOT NULL,
                badge                 TEXT NOT NULL,
                icon_hue              INTEGER NOT NULL,
                country               TEXT NOT NULL,
                description           TEXT NOT NULL,
                privacy               INTEGER NOT NULL,
                join_token            TEXT NOT NULL,
                required_rank         INTEGER NOT NULL,
                required_vehicles     INTEGER NOT NULL,
                required_garage_power INTEGER NOT NULL,
                created               INTEGER NOT NULL
            );

            -- a player can only be in one team
            CREATE TABLE IF NOT EXISTS team_members (
                player_id TEXT PRIMARY KEY,
                team_id   TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
                is_admin  INTEGER NOT NULL,
                joined    INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS members_by_team ON team_members(team_id);

            CREATE TABLE IF NOT EXISTS team_chests (
                team_id TEXT PRIMARY KEY REFERENCES teams(id) ON DELETE CASCADE,
                start   INTEGER NOT NULL,
                ready   INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS team_chest_meters (
                team_id   TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
                player_id TEXT NOT NULL,
                meters    REAL NOT NULL,
                PRIMARY KEY (team_id, player_id)
            );

            CREATE TABLE IF NOT EXISTS chat_messages (
                id        INTEGER PRIMARY KEY,
                team_id   TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
                sender_id TEXT NOT NULL,
                text      TEXT NOT NULL,
                time      INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS chat_by_team ON chat_messages(team_id, id);
            """);
    }

    // ---- players ----

    public long CountPlayers() => Query("SELECT COUNT(*) FROM players", r => r.GetInt64(0))[0];

    public GameSave? LoadSave(string playerId) =>
        Query("SELECT save FROM players WHERE id = $id", ReadSave, ("$id", playerId)).FirstOrDefault();

    public List<GameSave> LoadRecentSaves(int limit) =>
        Query("SELECT save FROM players ORDER BY updated DESC LIMIT $limit", ReadSave, ("$limit", limit));

    private static GameSave ReadSave(SqliteDataReader r) => new((byte[])r[0]);

    public void StoreSave(GameSave save) => Execute("""
        INSERT OR REPLACE INTO players (id, name, coins, gems, save, updated)
        VALUES ($id, $name, $coins, $gems, $save, $now)
        """,
        ("$id", save.PlayerId), ("$name", save.Name), ("$coins", save.Coins), ("$gems", save.Gems),
        ("$save", save.ToArray()), ("$now", Now()));

    public (float Uploaded, float Sent)? LoadSeasonSync(string playerId)
    {
        var rows = Query("SELECT uploaded, sent FROM season_sync WHERE player_id = $id",
            r => (r.GetFloat(0), r.GetFloat(1)), ("$id", playerId));
        return rows.Count > 0 ? rows[0] : null;
    }

    public void StoreSeasonSync(string playerId, (float Uploaded, float Sent) sync) => Execute(
        "INSERT OR REPLACE INTO season_sync (player_id, uploaded, sent) VALUES ($id, $uploaded, $sent)",
        ("$id", playerId), ("$uploaded", sync.Uploaded), ("$sent", sync.Sent));

    // ---- replays ----

    public void StoreReplay(Replay replay) => Execute("""
        INSERT INTO replays (id, player_id, vehicle, level, time, distance, finish_status, season, data, created)
        VALUES ($id, $player, $vehicle, $level, $time, $distance, $status, $season, $data, $now)
        """,
        ("$id", replay.Id), ("$player", replay.PlayerId), ("$vehicle", replay.Vehicle), ("$level", replay.Level),
        ("$time", replay.Time), ("$distance", replay.Distance), ("$status", replay.FinishStatus),
        ("$season", replay.SeasonId), ("$data", replay.Data), ("$now", Now()));

    public byte[]? LoadReplay(string id) =>
        Query("SELECT data FROM replays WHERE id = $id", r => (byte[])r[0], ("$id", id)).FirstOrDefault();

    public List<Run> LoadRuns(string level, string vehicle, string season) => Query("""
        SELECT player_id, id, vehicle, time, distance, finish_status, season FROM replays
        WHERE level = $level AND $vehicle IN ('', vehicle) AND $season IN ('', season)
        """,
        r => new Run(r.GetString(0), r.GetString(1), r.GetString(2), r.GetFloat(3), r.GetFloat(4), r.GetInt32(5), r.GetString(6)),
        ("$level", level), ("$vehicle", vehicle), ("$season", season));

    // newest first
    public List<FinishedRun> LoadFinishedRuns(string[] levels, string exceptPlayerId) => Query("""
        SELECT id, player_id, level FROM replays
        WHERE level IN (SELECT value FROM json_each($levels)) AND finish_status = 0 AND player_id <> $except
        ORDER BY created DESC LIMIT 3000
        """,
        r => new FinishedRun(r.GetString(0), r.GetString(1), r.GetString(2)),
        ("$levels", System.Text.Json.JsonSerializer.Serialize(levels)), ("$except", exceptPlayerId));

    // ---- teams ----

    private const string TeamColumns = """
        id, name, owner_id, icon, badge, icon_hue, country, description, privacy, join_token,
        required_rank, required_vehicles, required_garage_power, created
        """;

    private static Team ReadTeam(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2))
    {
        Icon = r.GetString(3),
        Badge = r.GetString(4),
        IconHue = r.GetInt64(5),
        Country = r.GetString(6),
        Description = r.GetString(7),
        Privacy = r.GetInt64(8),
        JoinToken = r.GetString(9),
        RequiredRank = r.GetInt64(10),
        RequiredVehicles = r.GetInt64(11),
        RequiredGaragePower = r.GetInt64(12),
        Created = r.GetInt64(13),
    };

    public Team? LoadTeam(string id) =>
        Query($"SELECT {TeamColumns} FROM teams WHERE id = $id COLLATE NOCASE", ReadTeam, ("$id", id)).FirstOrDefault();

    public List<Team> LoadTeams() => Query($"SELECT {TeamColumns} FROM teams ORDER BY created", ReadTeam);

    // an upsert and not a replace, a replace would delete the members too
    public void StoreTeam(Team t) => Execute($"""
        INSERT INTO teams ({TeamColumns})
        VALUES ($id, $name, $owner, $icon, $badge, $hue, $country, $description, $privacy, $token, $rank, $vehicles, $garage, $created)
        ON CONFLICT (id) DO UPDATE SET
            name = $name, owner_id = $owner, icon = $icon, badge = $badge, icon_hue = $hue, country = $country,
            description = $description, privacy = $privacy, join_token = $token, required_rank = $rank,
            required_vehicles = $vehicles, required_garage_power = $garage
        """,
        ("$id", t.Id), ("$name", t.Name), ("$owner", t.OwnerId), ("$icon", t.Icon), ("$badge", t.Badge),
        ("$hue", t.IconHue), ("$country", t.Country), ("$description", t.Description), ("$privacy", t.Privacy),
        ("$token", t.JoinToken), ("$rank", t.RequiredRank), ("$vehicles", t.RequiredVehicles),
        ("$garage", t.RequiredGaragePower), ("$created", t.Created));

    public void DeleteTeam(string id) => Execute("DELETE FROM teams WHERE id = $id", ("$id", id));

    private static Membership ReadMembership(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetBoolean(2));

    public Membership? LoadMembership(string playerId) => Query(
        "SELECT team_id, player_id, is_admin FROM team_members WHERE player_id = $id", ReadMembership, ("$id", playerId)).FirstOrDefault();

    public List<Membership> LoadMembers(string teamId) => Query(
        "SELECT team_id, player_id, is_admin FROM team_members WHERE team_id = $id ORDER BY is_admin DESC, joined", ReadMembership, ("$id", teamId));

    public void StoreMember(string teamId, string playerId, bool isAdmin) => Execute("""
        INSERT INTO team_members (player_id, team_id, is_admin, joined) VALUES ($player, $team, $admin, $now)
        ON CONFLICT (player_id) DO UPDATE SET team_id = $team, is_admin = $admin
        """,
        ("$player", playerId), ("$team", teamId), ("$admin", isAdmin), ("$now", Now()));

    public void DeleteMember(string playerId) => Execute("DELETE FROM team_members WHERE player_id = $id", ("$id", playerId));

    public TeamChest? LoadChest(string teamId) => Query("SELECT start, ready FROM team_chests WHERE team_id = $id",
        r => new TeamChest(r.GetInt64(0), r.GetInt64(1)), ("$id", teamId)).FirstOrDefault();

    // everyone starts from zero again
    public void StartChest(string teamId, TeamChest chest) => Execute("""
        DELETE FROM team_chest_meters WHERE team_id = $id;
        INSERT OR REPLACE INTO team_chests (team_id, start, ready) VALUES ($id, $start, $ready);
        """,
        ("$id", teamId), ("$start", chest.Start), ("$ready", chest.Ready));

    public List<(string PlayerId, float Meters)> LoadChestMeters(string teamId) => Query(
        "SELECT player_id, meters FROM team_chest_meters WHERE team_id = $id ORDER BY meters DESC",
        r => (r.GetString(0), r.GetFloat(1)), ("$id", teamId));

    public void AddChestMeters(string teamId, string playerId, float meters, float limit) => Execute("""
        INSERT INTO team_chest_meters (team_id, player_id, meters) VALUES ($team, $player, MIN($limit, $meters))
        ON CONFLICT (team_id, player_id) DO UPDATE SET meters = MIN($limit, meters + $meters)
        """,
        ("$team", teamId), ("$player", playerId), ("$meters", meters), ("$limit", limit));

    // ---- chat ----

    public void AddChatMessage(string teamId, string senderId, string text, long time) => Execute(
        "INSERT INTO chat_messages (team_id, sender_id, text, time) VALUES ($team, $sender, $text, $time)",
        ("$team", teamId), ("$sender", senderId), ("$text", text), ("$time", time));

    // oldest first
    public List<ChatMessage> LoadChat(string teamId, int limit)
    {
        var messages = Query("SELECT sender_id, text, time FROM chat_messages WHERE team_id = $team ORDER BY id DESC LIMIT $limit",
            r => new ChatMessage(r.GetString(0), r.GetString(1), r.GetInt64(2)), ("$team", teamId), ("$limit", limit));
        messages.Reverse();
        return messages;
    }

    // ---- helpers ----

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = Command(connection, "PRAGMA foreign_keys = ON", []);
        command.ExecuteNonQuery();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }
}

using System.IO.Compression;
using Hcr2Server.Protocol;

namespace Hcr2Server.Game;

public sealed record Ghost(string Id, byte[] Replay);

// finds opponents for a race. replay fields:
//   1 player id   3 vehicle   4 level   6 time   7 distance   8 finish status (0 = finished)   9 name
//   14 country   16 cup rank   18 place   24 content version   25 replay id
public sealed class Ghosts(Database db, Log log)
{
    private sealed record Bot(string Name, string Id, byte[] Replay);

    private static readonly string[] BotNames = ["Brad", "Nick", "Jack", "John", "Hans", "Johan", "Bob", "Keke", "Dmitri", "Camille"];

    private readonly Dictionary<string, Bot> _bots = [];
    private readonly Dictionary<string, List<Bot>> _botsByLevel = [];

    // the game has some recorded bots for the first cup, named ghost_<bot>_<stage>.dat
    public void LoadBots(string directory)
    {
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "ghost_*.dat"))
            {
                var file = Path.GetFileName(path);
                var data = File.ReadAllBytes(path);
                var replay = ProtoMessage.Parse(data);
                var bot = new Bot(file.Split('_')[1], $"cups/{file}", data);
                _bots[bot.Id] = bot;
                if (replay.Int(8) != 0) continue; // didn't finish
                if (!_botsByLevel.TryGetValue(replay.String(4), out var bots)) _botsByLevel[replay.String(4)] = bots = [];
                bots.Add(bot);
            }
        }
        log.Info($"{_bots.Count} bot replays loaded");
    }

    // one array per opponent with a ghost for every stage. real players close to your rank come first,
    // then the game's bots, then renamed copies of the real players, then made up ghosts.
    public List<Ghost[]> PickOpponents(Cup cup, GameSave player, int count)
    {
        var rivals = LoadRivals(player);
        var opponents = new List<Ghost[]>();

        // the very first cup is always against bots
        if (player.CupsFinished > 0)
        {
            opponents.AddRange(db.LoadFinishedRuns(cup.Levels, player.PlayerId)
                .GroupBy(run => run.PlayerId)
                .Where(runs => rivals.ContainsKey(runs.Key) && cup.Levels.All(level => runs.Any(r => r.LevelId == level)))
                .OrderBy(runs => Math.Abs(rivals[runs.Key].CupRank - player.CupRank))
                .ThenBy(_ => Random.Shared.Next())
                .Take(count)
                .Select(runs => cup.Levels.Select(level => PickRun(runs.Where(r => r.LevelId == level))).ToArray()));
        }
        var real = opponents.Count;

        opponents.AddRange(BotsFor(cup)
            .OrderBy(_ => Random.Shared.Next())
            .Take(count - real)
            .Select(bots => bots.Select((bot, stage) => new Ghost(bot.Id, Prepare(bot.Replay, bot.Id, cup.Levels[stage]))).ToArray()));

        for (var copy = 1; real > 0 && opponents.Count < count; copy++)
            opponents.Add(opponents[(copy - 1) % real].Select(ghost => Copy(ghost, copy)).ToArray());

        for (var slot = opponents.Count; slot < count; slot++)
        {
            opponents.Add(cup.Levels.Select(level =>
            {
                var id = $"syn-{cup.Id}-{level}-{slot}";
                return new Ghost(id, MakeUp(id, level, slot, rivals.Values));
            }).ToArray());
        }
        return opponents;
    }

    // a cup only comes with the ghosts of its first stage, the game asks for the others by id
    public byte[] Find(string id, string level, int slot, GameSave player, bool allowOwn)
    {
        if (_bots.TryGetValue(id, out var bot)) return Prepare(bot.Replay, id, level);
        if (db.LoadReplay(id) is { } replay && (allowOwn || ProtoMessage.Parse(replay).String(1) != player.PlayerId))
            return Prepare(replay, id, level);

        // copies are called <original id>-x<number>
        var x = id.LastIndexOf("-x", StringComparison.Ordinal);
        if (x > 0 && int.TryParse(id[(x + 2)..], out var copy) && db.LoadReplay(id[..x]) is { } original)
            return Copy(new Ghost(id[..x], Prepare(original, id[..x], level)), copy).Replay;

        return MakeUp(id, level, slot, LoadRivals(player).Values);
    }

    // in the tutorial you only meet others who are still in it
    private Dictionary<string, GameSave> LoadRivals(GameSave player) => db.LoadRecentSaves(200)
        .Where(s => s.PlayerId != player.PlayerId && (player.IsPastTutorial || !s.IsPastTutorial))
        .ToDictionary(s => s.PlayerId);

    private Ghost PickRun(IEnumerable<FinishedRun> runs)
    {
        var newest = runs.Take(3).ToArray();
        var run = newest[Random.Shared.Next(newest.Length)];
        return new Ghost(run.ReplayId, Prepare(db.LoadReplay(run.ReplayId)!, run.ReplayId, run.LevelId));
    }

    // bots that finished every stage of the cup
    private IEnumerable<Bot[]> BotsFor(Cup cup)
    {
        var stages = cup.Levels.Select(level => _botsByLevel.GetValueOrDefault(level) ?? []).ToArray();
        foreach (var first in stages[0])
        {
            var bots = stages.Select(s => s.Find(b => b.Name == first.Name)).OfType<Bot>().ToArray();
            if (bots.Length == stages.Length) yield return bots;
        }
    }

    private static byte[] Prepare(byte[] data, string id, string level)
    {
        var replay = ProtoMessage.Parse(data).Set(2, 1).Set(25, id);
        if (level.Length > 0) replay.Set(4, level);
        // old ghosts use different coordinates and the game goes by this version, so only fill it in if it's missing
        if (replay.Int(24) == 0) replay.Set(24, RequestHandler.ContentVersion);
        if (!HasFrames(replay)) replay.Set(22, DrawFrames(replay.Float(6), replay.Float(7)));
        return replay.ToArray();
    }

    private static Ghost Copy(Ghost ghost, int number)
    {
        var id = $"{ghost.Id}-x{number}";
        var replay = ProtoMessage.Parse(ghost.Replay)
            .Set(1, $"bot-{id}")
            .Set(9, BotNames[(number - 1) % BotNames.Length])
            .Set(25, id);
        return new Ghost(id, replay.ToArray());
    }

    // a ghost that just drives to the finish. takes name and looks from a real player if there is one
    private static byte[] MakeUp(string id, string level, int slot, IEnumerable<GameSave> players)
    {
        var player = players.ElementAtOrDefault(slot);
        var vehicle = player?.FirstVehicle ?? "jeep";
        var time = 28f + (slot + 1) * 4.5f;
        var distance = 360f + (slot + 1) * 20f;
        var driver = player is { Driver.Length: > 0 }
            ? player.Driver
            : new ProtoMessage().Set(1, "default").Set(2, "default").Set(3, "default").Set(4, "farmer").ToArray();

        return new ProtoMessage()
            .Set(1, player?.PlayerId ?? $"bot-{slot}")
            .Set(2, 1)
            .Set(3, vehicle)
            .Set(4, level)
            .Set(6, time)
            .Set(7, distance)
            .Set(8, 0)
            .Set(9, player?.Name ?? BotNames[slot % BotNames.Length])
            .Set(10, Guid.NewGuid().ToString())
            .Add(11, new ProtoMessage().Set(1, "chassis").Set(2, $"{vehicle}_blue"))
            .Add(11, new ProtoMessage().Set(1, "wheel").Set(2, $"{vehicle}_tire-hcr"))
            .Set(12, driver)
            .Set(13, 4f)
            .Set(14, player?.Country ?? "us")
            .Set(16, Math.Max(player?.CupRank ?? 0f, 1f))
            .Add(17, time - 0.5f)
            .Add(17, time + 0.5f)
            .Set(18, slot + 2)
            .Set(21, DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            .Set(22, DrawFrames(time, distance))
            .Set(23, 2)
            .Set(24, RequestHandler.ContentVersion)
            .Set(25, id)
            .ToArray();
    }

    // frames are in 5, 19 or 20, or compressed in 22 (zlib starts with 0x78)
    private static bool HasFrames(ProtoMessage replay) =>
        replay.Bytes(5).Length > 0 || replay.Bytes(19).Length > 0 || replay.Bytes(20).Length > 0 ||
        replay.Bytes(22) is [0x78, _, _, _, ..];

    // a straight run slightly downhill, a meter is about 103 units.
    // only the chassis has world coordinates, the rest is relative to it.
    private static byte[] DrawFrames(float seconds, float meters)
    {
        if (seconds <= 0) seconds = 30f;
        if (meters <= 0) meters = 350f;
        var count = Math.Clamp((int)(seconds / 0.2f), 5, 120);

        var frames = new ProtoMessage();
        for (var i = 0; i < count; i++)
        {
            var progress = i / (count - 1f);
            var x = progress * meters * 103f;
            var wheelAngle = -x * 2.4f;
            var bodies = new ProtoMessage()
                .Add(1, Body("chassis", x, 150f - 0.055f * x, -3.15f))
                .Add(1, Body("frontWheel", 115f, -85f, wheelAngle))
                .Add(1, Body("rearWheel", -115f, -80f, wheelAngle))
                .Add(1, Body("pelvis", -30f, -25f, 15f))
                .Add(1, Body("driverBody", -40f, 45f, 15f))
                .Add(1, Body("driverHead", -11f, 98f, 0f));
            frames.Add(1, new ProtoMessage().Set(1, progress * seconds).Set(2, bodies));
        }

        var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest)) zlib.Write(frames.ToArray());
        return output.ToArray();
    }

    private static ProtoMessage Body(string id, float x, float y, float angle) => new ProtoMessage()
        .Set(1, id)
        .Set(2, new ProtoMessage().Set(1, x).Set(2, y))
        .Set(3, angle);
}

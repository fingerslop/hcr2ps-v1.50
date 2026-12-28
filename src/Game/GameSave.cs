using Hcr2Server.Protocol;

namespace Hcr2Server.Game;

// the player's save file. ranks are points / 1000, so 50 is legendary.
// whatever has no property here is just passed through.
public sealed class GameSave(ProtoMessage message)
{
    public const float BronzeTwo = 2f;
    public const float Legendary = 50f;

    private const int NameApproved = 3;

    public GameSave(byte[] data) : this(ProtoMessage.Parse(data)) { }

    // for players we have no save of
    public static GameSave Unknown(string playerId) =>
        new(new ProtoMessage().Set(1, playerId).Set(2, "Player").Set(3, "us"));

    public byte[] ToArray() => message.ToArray();

    public string PlayerId => message.String(1);
    public string Name => message.String(2) is { Length: > 0 } name ? name : "Player";
    public string Country => message.String(3) is { Length: > 0 } country ? country : "us";
    public long Coins => message.Int(4);
    public long Gems => message.Int(24);
    public byte[] Driver => message.Bytes(32);
    public float BestCupRank => message.Float(49);
    public long CupsFinished => message.Int(62);
    public long GaragePower => message.Int(220);
    public IEnumerable<byte[]> Vehicles => message.ByteArrays(18);
    public string FirstVehicle => message.Messages(18).FirstOrDefault()?.String(1) is { Length: > 0 } id ? id : "jeep";

    public float CupRank { get => message.Float(42); set => message.Set(42, value); }

    // the higher version wins, both here and in the game
    public long Version { get => message.Int(58); set => message.Set(58, value); }

    // ---- team ----

    public string TeamId { get => message.String(65); set => message.Set(65, value); }
    public ProtoMessage TeamStatus { get => message.Message(201); set => message.Set(201, value); }

    // ---- season ----

    public ProtoMessage SeasonStatus { get => message.Message(73); set => message.Set(73, value); }
    public float SeasonRank { get => message.Float(150); set => message.Set(150, value); }
    public float TotalSeasonRank { get => message.Float(151); set => message.Set(151, value); }
    public float BestSeasonRank { get => message.Float(152); set => message.Set(152, value); }
    public string SeasonId { set => message.Set(153, value); }

    public void ArchiveSeason(ProtoMessage status)
    {
        var seasons = message.ByteArrays(180).Append(status.ToArray()).TakeLast(12).ToList();
        message.Remove(180);
        foreach (var season in seasons) message.Add(180, season);
    }

    // ---- tutorial ----

    // -1 in a new save, then it counts up. the game sets it to -2 when the tutorial is over
    private long TutorialState => message.Int(61);

    public bool InFirstRace => TutorialState == -1;
    public bool IsPastTutorial => TutorialState == -2 && Math.Max(CupRank, BestCupRank) >= BronzeTwo;

    // ---- things the game waits for ----

    // the game doesn't upload replays until the server has approved the name
    public bool ApproveName()
    {
        if (message.String(2).Length == 0 || InFirstRace || message.Int(208) == NameApproved) return false;
        message.Set(208, NameApproved);
        return true;
    }

    // the game marks patched clients as cheaters, and you can't get here without one
    public bool ClearCheaterFlag()
    {
        if (message.Int(67) == 0) return false;
        message.Set(67, 0);
        return true;
    }

    // you can't drop out of legendary, only season points go up and down from there
    public bool KeepLegendary()
    {
        if (CupRank >= Legendary || BestCupRank < Legendary) return false;
        CupRank = Legendary;
        return true;
    }

    // ---- adventure ----

    // best distance per vehicle and map
    public IEnumerable<(string Vehicle, string Level, float Distance)> Distances =>
        from vehicle in message.Messages(18)
        from record in vehicle.Messages(10)
        select (vehicle.String(1), record.String(1), record.Float(2));

    // a star per meter for every vehicle and map, up to 10000. hard maps give three per meter up to 5000 m
    public int AdventureStars => (int)Distances
        .GroupBy(d => (d.Vehicle, MapOf(d.Level)))
        .Sum(map =>
        {
            double best = map.Max(d => d.Distance);
            return map.Any(d => IsHardMap(d.Level)) ? Math.Min(best, 5000) * 3 : Math.Min(best, 10000);
        });

    // the gloomvale tracks count as one map
    private static string MapOf(string level) => level.StartsWith("dark_forest_distance") ? "dark_forest" : level;

    private static bool IsHardMap(string level) => level == "forest_trials" || level.Contains("_hard_") || level.EndsWith("_hard");

    // runs are uploaded right away but the save only much later, so add the run here
    // or the new stars don't show up until then
    public bool RecordDistance(string vehicleId, string level, float distance) =>
        level.Length > 0 && distance > 0 && message.EditFirst(18, vehicle =>
        {
            if (vehicle.String(1) != vehicleId) return false;
            if (vehicle.Messages(10).All(r => r.String(1) != level))
            {
                vehicle.Add(10, new ProtoMessage().Set(1, level).Set(2, distance));
                return true;
            }
            return vehicle.EditFirst(10, record =>
            {
                if (record.String(1) != level || record.Float(2) >= distance) return false;
                record.Set(2, distance);
                return true;
            });
        });

    // 224 is the star count, 227 is where the counter on screen starts
    public void UpdateStars()
    {
        var stars = AdventureStars;
        if (stars > 0) message.Set(224, (float)stars).Set(227, (float)stars);
    }

    // ---- what other players see ----

    public ProtoMessage ToProfile(string? teamId = null, bool isTeamAdmin = false)
    {
        teamId ??= TeamId;
        var bestSeason = Math.Max(BestSeasonRank, SeasonRank);
        var bestCup = Math.Max(BestCupRank, CupRank);
        var stars = AdventureStars;

        var profile = new ProtoMessage().Set(1, PlayerId).Set(2, Name).Set(3, Country).Set(4, CupRank);
        if (Driver.Length > 0) profile.Set(5, Driver);
        if (SeasonRank > 0) profile.Set(6, SeasonRank);
        if (bestSeason > 0) profile.Set(7, bestSeason);
        if (bestCup > 0) profile.Set(8, bestCup);
        if (teamId.Length > 0) profile.Set(10, teamId);
        if (isTeamAdmin) profile.Set(11, true);
        profile.Set(12, GaragePower);
        if (stars > 0) profile.Set(13, (float)stars);
        return profile;
    }

    public ProtoMessage ToAdventurerStatus()
    {
        var status = new ProtoMessage().Set(1, (float)AdventureStars);
        foreach (var vehicle in Vehicles) status.Add(2, vehicle);
        return status;
    }
}

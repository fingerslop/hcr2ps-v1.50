using System.Text.RegularExpressions;
using Hcr2Server.Protocol;

namespace Hcr2Server.Game;

public sealed record LeaderboardFilter(string? Country = null, IReadOnlyCollection<string>? Players = null, string Vehicle = "", string SeasonId = "")
{
    public bool Allows(GameSave save) =>
        (Country is null || save.Country.Equals(Country, StringComparison.OrdinalIgnoreCase)) &&
        (Players is null || Players.Contains(save.PlayerId));
}

public sealed partial class Leaderboards(Database db)
{
    public List<ProtoMessage> ByCupRank(LeaderboardFilter filter) => ByRank(filter, s => s.CupRank, 1000);
    public List<ProtoMessage> ByAdventureStars(LeaderboardFilter filter) => ByRank(filter, s => s.AdventureStars, 1);

    private List<ProtoMessage> ByRank(LeaderboardFilter filter, Func<GameSave, float> rankOf, int pointsPerRank) =>
        db.LoadRecentSaves(1000)
            .Where(filter.Allows)
            .Select(save => (Save: save, Rank: rankOf(save)))
            .OrderByDescending(x => x.Rank)
            .Select(x => Row(x.Save, new Run(x.Save.PlayerId, "", "jeep", 0, 0, 0, ""), x.Rank)
                .Set(5, (long)MathF.Round(x.Rank * pointsPerRank))
                .Set(13, x.Rank))
            .ToList();

    // everyone's best run on a level, by distance on adventure maps and by time everywhere else
    public List<ProtoMessage> ByLevel(string level, LeaderboardFilter filter)
    {
        var saves = db.LoadRecentSaves(1000).Where(filter.Allows).ToDictionary(s => s.PlayerId);
        var byDistance = IsAdventure(level);
        IEnumerable<Run> runs = db.LoadRuns(level, filter.Vehicle, filter.SeasonId).Where(r => saves.ContainsKey(r.PlayerId));

        if (byDistance)
        {
            // not every run gets uploaded, but the save has all the records
            var records = from save in saves.Values
                          from d in save.Distances
                          where IsSameMap(d.Level, level) && (filter.Vehicle.Length == 0 || filter.Vehicle == d.Vehicle)
                          select new Run(save.PlayerId, "", d.Vehicle, 0, d.Distance, 0, "");
            runs = runs.Concat(records).OrderByDescending(r => r.Distance);
        }
        else
        {
            runs = runs.OrderBy(r => r.FinishStatus != 0 || r.Time <= 0).ThenBy(r => r.Time);
        }

        return runs.DistinctBy(r => r.PlayerId).Select(run =>
        {
            var save = saves[run.PlayerId];
            return Row(save, run, byDistance ? save.AdventureStars : save.CupRank)
                .Set(5, byDistance ? (long)MathF.Round(run.Distance) : 0)
                .Set(6, level)
                .Set(13, byDistance ? run.Distance : run.Time);
        }).ToList();
    }

    private static ProtoMessage Row(GameSave save, Run run, float rank) => new ProtoMessage()
        .Set(1, save.PlayerId)
        .Set(2, save.Name)
        .Set(3, run.Time)
        .Set(4, run.Distance)
        .Set(8, run.FinishStatus)
        .Set(9, run.ReplayId)
        .Set(10, save.Country)
        .Set(11, run.Vehicle)
        .Set(22, rank)
        .Set(25, run.SeasonId);

    public static ProtoMessage Page(IEnumerable<ProtoMessage> rows, long offset, string filter, string level)
    {
        var skip = (int)Math.Clamp(offset, 0, int.MaxValue - 1);
        var page = new ProtoMessage().Set(1, skip + 1);
        foreach (var row in rows.Skip(skip).Take(50)) page.Add(2, row);
        return page.Set(3, filter).Set(4, level).Set(5, skip);
    }

    private static bool IsAdventure(string level) =>
        level.Contains("distance") || level.Contains("adventure") || level == "forest_trials";

    // the game asks for a variant like countryside_distance_01_14, the save only has the map
    private static bool IsSameMap(string saved, string requested)
    {
        var map = VariantNumber().Replace(requested, "");
        return saved == requested || saved == map || saved.StartsWith(map + "_") || map.StartsWith(saved + "_");
    }

    [GeneratedRegex(@"_\d+$")]
    private static partial Regex VariantNumber();
}

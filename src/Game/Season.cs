using Hcr2Server.Protocol;

namespace Hcr2Server.Game;

// seasons start once a player is legendary. fields of the season status in the save:
//   2 highest rank   3 ended   4 rank at the start   5 end time   6 season id
//   7 premium pass   8 claimed rewards   9 rank shown on screen   10 bonus chest claimed
public sealed class Season(SeasonConfig config)
{
    public string Id => config.Id;
    public long Length => Math.Max(1, config.DurationDays) * 86400L;

    public bool IsRunning(GameSave? save) =>
        config.Enabled && save is not null && save.SeasonStatus.String(6) == config.Id && !save.SeasonStatus.Bool(3);

    public long EndFor(GameSave? save) => IsRunning(save) ? save!.SeasonStatus.Int(5) : config.EndTimestamp;

    // starts the season when it's due, returns true if the save was changed
    public bool Update(GameSave save)
    {
        if (!config.Enabled || save.CupRank < GameSave.Legendary) return false;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var status = save.SeasonStatus;
        if (IsRunning(save) && status.Int(5) > now)
        {
            if (save.SeasonRank <= Math.Min(status.Float(2), save.BestSeasonRank)) return false;
            SetRank(save, save.SeasonRank); // new personal best
            return true;
        }

        if (status.String(6).Length > 0)
        {
            var highest = Math.Max(status.Float(2), save.SeasonRank);
            save.ArchiveSeason(status.Set(2, highest).Set(3, true).Set(9, save.SeasonRank));
            save.SeasonRank = 0f;
        }

        var end = config.EndTimestamp > 0 ? config.EndTimestamp : now + Length;
        while (end <= now) end += Length;
        save.SeasonStatus = new ProtoMessage()
            .Set(3, false)
            .Set(4, save.SeasonRank)
            .Set(5, end)
            .Set(6, config.Id)
            .Set(9, save.SeasonRank);
        save.SeasonId = config.Id;
        SetRank(save, save.SeasonRank);
        return true;
    }

    // leaves field 9 alone, the game animates from there to the new rank
    public static void SetRank(GameSave save, float rank)
    {
        save.SeasonRank = rank;
        save.TotalSeasonRank = Math.Max(save.TotalSeasonRank, rank);
        save.BestSeasonRank = Math.Max(save.BestSeasonRank, rank);
        var status = save.SeasonStatus;
        save.SeasonStatus = status.Set(2, Math.Max(status.Float(2), rank));
    }

    // the server gives points for cups, the game adds points for tasks on its own. so the rank is
    // what we have stored plus whatever the game added since its last upload. sync is that upload and
    // what we answered. the game can miss the answer, so check the difference to both.
    public bool MergeRank(GameSave upload, GameSave? stored, ref (float Uploaded, float Sent)? sync)
    {
        var uploaded = upload.SeasonRank;
        if (!IsRunning(upload) || !IsRunning(stored))
        {
            sync = (uploaded, uploaded);
            return false;
        }

        var last = sync ?? (stored!.SeasonRank, stored.SeasonRank);
        var reward = 0f;
        if (IsReward(uploaded - last.Sent)) reward = uploaded - last.Sent;
        else if (IsReward(uploaded - last.Uploaded)) reward = uploaded - last.Uploaded;

        var rank = stored!.SeasonRank + reward;
        sync = (uploaded, rank);
        if (Math.Abs(uploaded - rank) < 0.0005f) return false;
        SetRank(upload, rank);
        return true;
    }

    // rewards come in steps of 50 points, anything else is an old save
    private static bool IsReward(float gain) => gain is > 0.04f and < 2f && Math.Abs(gain * 20f - MathF.Round(gain * 20f)) < 0.02f;
}

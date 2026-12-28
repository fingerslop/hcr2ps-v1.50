using Hcr2Server.Game;
using Hcr2Server.Net;

namespace Hcr2Server.Protocol;

public sealed class RequestHandler
{
    public const int ContentVersion = 57;

    // the game only sends this back to us, any number works
    private const long SessionId = 0x1122334455667788;

    private readonly Database _db;
    private readonly Ghosts _ghosts;
    private readonly Season _season;
    private readonly Leaderboards _leaderboards;
    private readonly Teams _teams;
    private readonly Log _log;

    public RequestHandler(Database db, Ghosts ghosts, Season season, Log log)
    {
        _db = db;
        _ghosts = ghosts;
        _season = season;
        _leaderboards = new Leaderboards(db);
        _teams = new Teams(db, season, log);
        _log = log;
    }

    public ProtoMessage Handle(Connection connection, ProtoMessage message)
    {
        // only the first message has the platform (7) in it
        if (message.Has(7)) return SayHello(connection, message);

        var playerId = message.String(6);
        var request = new Request(connection, message, playerId.Length > 0 ? playerId : connection.PlayerId);
        _log.Info($"#{connection.Id} {request.Type}");
        try
        {
            Dispatch(request);
        }
        catch (Exception e)
        {
            // still send a reply, the game gets stuck without one
            _log.Error($"#{connection.Id} {request.Type} failed: {e}");
        }
        return request.Reply;
    }

    private ProtoMessage SayHello(Connection connection, ProtoMessage hello)
    {
        connection.PlayerId = hello.String(6);
        _log.Info($"#{connection.Id} is player {connection.PlayerId}");
        return new ProtoMessage()
            .Set(3, 1)
            .Set(4, SessionId)
            .Set(19, ServerTime(connection))
            .Set(52, 3);
    }

    private static ProtoMessage ServerTime(Connection connection) => new ProtoMessage().Set(1, connection.NextServerTime());

    private void Dispatch(Request request)
    {
        switch (request.Type)
        {
            case RequestType.GetGameParameters:
            case RequestType.GetTime:
                request.Reply.Set(19, ServerTime(request.Connection));
                break;

            case RequestType.StoreSave: StoreSave(request); break;
            case RequestType.LoadSave: LoadSave(request); break;
            case RequestType.RequestPlayers: ShowPlayers(request); break;
            case RequestType.AdventurerStatus:
                request.Reply.Set(76, SaveOf(request).ToAdventurerStatus());
                break;
            case RequestType.RequestSeasonReset:
                request.Reply.Set(69, 0f).Set(70, 0f);
                break;

            case RequestType.RequestCups:
            case RequestType.RequestBossCup:
                SendCups(request);
                break;
            case RequestType.FinishCup: FinishCup(request); break;

            case RequestType.StoreReplay:
            case RequestType.StoreAdventureReplay:
            case RequestType.StoreCupReplay:
            case RequestType.StoreTimeTrialReplay:
            case RequestType.StoreAdventureBest:
            case RequestType.StoreEventReplay:
                StoreReplay(request);
                break;
            case RequestType.RequestCupReplays:
            case RequestType.RequestAdventureReplays:
                request.Reply.Set(33, Replays(request, allowOwn: false).Aggregate(new ProtoMessage(), (race, replay) => race.Add(13, replay)));
                break;
            case RequestType.RequestReplays:
                foreach (var replay in Replays(request, allowOwn: true)) request.Reply.Add(13, replay);
                break;
            case RequestType.RequestReplay:
                foreach (var replay in Replays(request, allowOwn: true).Take(1)) request.Reply.Set(9, replay);
                break;

            case RequestType.CupRankLeaderboard:
            case RequestType.HallOfFame:
            case RequestType.AdventurerLeaderboard:
            case RequestType.AdventurerLeaderboardFriends:
            case RequestType.TeamLeaderboard202:
            case RequestType.TeamLeaderboard225:
            case RequestType.Leaderboard4:
            case RequestType.Leaderboard5:
            case RequestType.Leaderboard32:
            case RequestType.Leaderboard33:
            case RequestType.Leaderboard42:
            case RequestType.Leaderboard43:
                ShowLeaderboard(request);
                break;
            case RequestType.Standings23:
            case RequestType.Standings24:
            case RequestType.Standings25:
                ShowStandings(request);
                break;

            case RequestType.CreateTeam: _teams.Create(request); break;
            case RequestType.UpdateTeam: _teams.Update(request); break;
            case RequestType.JoinTeam: _teams.Join(request); break;
            case RequestType.LeaveTeam: _teams.Leave(request); break;
            case RequestType.RemoveTeam: _teams.Remove(request); break;
            case RequestType.AddTeamAdmin: _teams.SetAdmin(request, true); break;
            case RequestType.RemoveTeamAdmin: _teams.SetAdmin(request, false); break;
            case RequestType.GetOwnTeam:
            case RequestType.TeamChestContribution:
                _teams.ShowInfo(request);
                break;
            case RequestType.RequestTeams: _teams.List(request); break;
            case RequestType.RecommendedTeams: _teams.Recommend(request); break;
            case RequestType.SearchTeams: _teams.SearchByName(request); break;
            case RequestType.AdvancedTeamSearch: _teams.AdvancedSearch(request); break;
            case RequestType.TeamSeasonStatus: _teams.ShowSeason(request); break;
        }
    }

    private GameSave SaveOf(Request request) => _db.LoadSave(request.PlayerId) ?? GameSave.Unknown(request.PlayerId);

    // ---- save files ----

    // sending a save back makes the game reload it, which interrupts the tutorial and opening chests.
    // so only do it if there's something in it the game doesn't know yet.
    private void StoreSave(Request request)
    {
        var save = new GameSave(request.Body.Bytes(50));
        if (save.PlayerId.Length == 0) return;
        request.Connection.PlayerId = save.PlayerId;

        var stored = _db.LoadSave(save.PlayerId);
        if (stored is not null && save.Version < stored.Version)
        {
            _log.Info($"{save.PlayerId} has an old save ({save.Version} < {stored.Version}), sending ours");
            Fix(stored, stored);
            _db.StoreSave(stored);
            request.Reply.Set(50, stored.ToArray());
            return;
        }

        var sync = _db.LoadSeasonSync(save.PlayerId);
        var changed = _season.MergeRank(save, stored, ref sync);
        _db.StoreSeasonSync(save.PlayerId, sync!.Value);

        changed |= Fix(save, stored);
        if (changed)
        {
            save.Version++;
            request.Reply.Set(50, save.ToArray());
        }
        _db.StoreSave(save);
        _log.Info($"{save.PlayerId} saved: {save.Name}, rank {save.CupRank:F2}, season {save.SeasonRank:F2}, {save.AdventureStars} stars");
    }

    private void LoadSave(Request request)
    {
        if (_db.LoadSave(request.PlayerId) is not { } save) return;
        if (Fix(save, save))
        {
            save.Version++;
            _db.StoreSave(save);
        }
        request.Reply.Set(50, save.ToArray());
    }

    private bool Fix(GameSave save, GameSave? stored)
    {
        var changed = _teams.UpdateSave(save, stored);
        changed |= _teams.CollectChestMeters(save);
        changed |= save.ApproveName();
        changed |= save.ClearCheaterFlag();
        changed |= save.KeepLegendary();
        changed |= _season.Update(save);
        save.UpdateStars();
        return changed;
    }

    private void ShowPlayers(Request request)
    {
        foreach (var id in request.Body.Strings(35).DefaultIfEmpty(request.PlayerId))
            request.Reply.Add(55, (_db.LoadSave(id) ?? GameSave.Unknown(id)).ToProfile());
    }

    // ---- cups ----

    private void FinishCup(Request request)
    {
        foreach (var replay in request.Body.Messages(13)) Store(request, replay);

        // cup points are in the uploaded save later, but the game ignores season points
        // without fingersoft's season data, so add those here
        var save = SaveOf(request);
        var place = (int)request.Body.Int(59);
        var points = Cups.SeasonPoints(boss: false);
        SendCups(request);
        if (place < 1 || place > points.Length || save.CupRank < GameSave.Legendary || !_season.IsRunning(save)) return;
        Season.SetRank(save, Math.Max(0f, save.SeasonRank + points[place - 1]));
        _db.StoreSave(save);
        _log.Info($"{save.PlayerId} finished a cup in place {place}, season {save.SeasonRank:F3}");
    }

    // a cup (43) per opponent with the ids of their ghosts, the ghosts of the first stage,
    // and the rank you get for each place
    private void SendCups(Request request)
    {
        var save = SaveOf(request);
        var isBoss = request.Type == RequestType.RequestBossCup;
        var rank = Math.Max(save.CupRank, save.BestCupRank);
        var isLegendary = rank >= GameSave.Legendary;

        // after a cup the game wants the next ones, including what that win unlocks
        var nextRank = request.Type == RequestType.FinishCup ? rank + Cups.RankPoints(rank, boss: false)[0] : rank;
        var wanted = Cups.Find(request.Body.String(44));
        var cups = wanted is not null ? [wanted] : Cups.UnlockedAt(nextRank).TakeLast(9).ToArray();

        var race = new ProtoMessage();
        foreach (var cup in cups)
        {
            foreach (var ghosts in _ghosts.PickOpponents(cup, save, isBoss ? 1 : 3))
            {
                var message = new ProtoMessage().Set(1, cup.Id);
                foreach (var ghost in ghosts) message.Add(2, ghost.Id);
                request.Reply.Add(43, message.Set(3, ContentVersion));
                race.Add(13, ghosts[0].Replay);
            }
        }

        foreach (var points in Cups.RankPoints(save.CupRank, isBoss))
            race.Add(33, isLegendary ? GameSave.Legendary : Math.Max(0f, save.CupRank + points));
        if (isLegendary)
        {
            foreach (var points in Cups.SeasonPoints(isBoss))
                race.Add(34, Math.Max(0f, save.SeasonRank + points));
        }
        request.Reply.Set(33, race).Set(58, true);
    }

    // ---- replays ----

    private void StoreReplay(Request request)
    {
        var replay = request.Body.Message(9);
        var id = Store(request, replay);

        var save = SaveOf(request);
        if (request.Type == RequestType.StoreAdventureReplay && save.RecordDistance(replay.String(3), replay.String(4), replay.Float(7)))
        {
            save.UpdateStars();
            _db.StoreSave(save);
        }
        request.Reply.Set(25, id).Set(76, save.ToAdventurerStatus());
    }

    private string Store(Request request, ProtoMessage replay)
    {
        var id = Guid.NewGuid().ToString("N");
        replay.Set(25, id);
        if (replay.String(1).Length == 0) replay.Set(1, request.PlayerId);
        if (replay.String(9).Length == 0) replay.Set(9, SaveOf(request).Name);
        _db.StoreReplay(new Replay(id, replay.String(1), replay.String(3), replay.String(4), replay.Float(6), replay.Float(7),
            (int)replay.Int(8), replay.String(29), replay.ToArray()));
        return id;
    }

    private IEnumerable<byte[]> Replays(Request request, bool allowOwn)
    {
        var player = SaveOf(request);
        var level = request.Body.String(17);
        return request.Body.Strings(25).Select((id, slot) => _ghosts.Find(id, level, slot, player, allowOwn));
    }

    // ---- leaderboards ----

    private void ShowLeaderboard(Request request)
    {
        var level = request.Body.String(17);
        var scope = request.Body.String(28); // global, friends or a country
        var filter = Filter(request, scope);
        var rows = request.Type switch
        {
            RequestType.TeamLeaderboard202 or RequestType.TeamLeaderboard225 => _teams.Leaderboard(filter.Country),
            RequestType.AdventurerLeaderboard or RequestType.AdventurerLeaderboardFriends => _leaderboards.ByAdventureStars(filter),
            _ when level.Length > 0 => _leaderboards.ByLevel(level, filter),
            _ => _leaderboards.ByCupRank(filter),
        };
        request.Reply.Set(31, Leaderboards.Page(rows, request.Body.Int(30), scope, level));
    }

    private static LeaderboardFilter Filter(Request request, string scope)
    {
        var friends = request.Body.Strings(35).ToHashSet();
        if (scope == "friends") friends.Add(request.PlayerId);
        var country = request.Body.String(29);
        if (country.Length == 0 && scope.Length == 2) country = scope;
        return new LeaderboardFilter(
            country.Length == 2 ? country : null,
            friends.Count > 0 ? friends : null,
            request.Body.String(32),
            request.Body.String(71));
    }

    // your place in the world, in your country and among friends. 0 = not on the board
    private void ShowStandings(Request request)
    {
        var level = request.Body.String(17);
        var save = SaveOf(request);
        var friends = request.Body.Strings(35).Append(request.PlayerId).ToHashSet();
        var world = PlaceIn(new LeaderboardFilter());
        var country = PlaceIn(new LeaderboardFilter(Country: save.Country));
        var amongFriends = PlaceIn(new LeaderboardFilter(Players: friends));

        request.Reply.Set(34, new ProtoMessage()
            .Set(1, level)
            .Set(2, world)
            .Set(3, country)
            .Set(4, amongFriends)
            .Set(5, world > 0)
            .Set(6, country > 0)
            .Set(7, amongFriends > 0));

        int PlaceIn(LeaderboardFilter filter) =>
            _leaderboards.ByLevel(level, filter).FindIndex(row => row.String(1) == request.PlayerId) + 1;
    }
}

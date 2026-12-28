using Hcr2Server.Protocol;

namespace Hcr2Server.Game;

// racing teams. in requests and replies 45 is a team id, 46 one team, 47 a list of teams,
// 48 a list of team ids and 55 player profiles.
public sealed class Teams(Database db, Season season, Log log)
{
    private const int MaxMembers = 50;
    private const int MaxResults = 20;
    private const long Week = 7 * 86400;
    private const float MaxChestMeters = 2_500_000;

    // ---- requests ----

    public void Create(Request request)
    {
        if (OwnTeam(request) is { } existing)
        {
            ReplyWithTeams(request, [existing]);
            return;
        }

        var wanted = request.Body.Message(46);
        var team = Apply(wanted, new Team($"T{Guid.NewGuid():N}"[..11], $"Team {request.PlayerId[..Math.Min(6, request.PlayerId.Length)]}", request.PlayerId)
        {
            Created = Now(),
        });
        db.StoreTeam(team);
        db.StoreMember(team.Id, request.PlayerId, isAdmin: true);
        ReplyWithTeams(request, [team]);
        log.Info($"{request.PlayerId} created team {team.Name} ({team.Id})");
    }

    public void Update(Request request)
    {
        var wanted = request.Body.Message(46);
        var team = FindTeam(request, wanted.String(1));
        if (team is null || !IsAdmin(request.PlayerId, team)) return;

        team = Apply(wanted, team);
        db.StoreTeam(team);
        ReplyWithTeams(request, [team]);
    }

    // takes over whatever the game sent and keeps the rest
    private static Team Apply(ProtoMessage wanted, Team team)
    {
        var requirements = wanted.Message(33);
        var hasRequirements = wanted.Has(33);
        return team with
        {
            Name = wanted.String(2).Trim() is { Length: > 0 } name ? name : team.Name,
            Icon = wanted.Has(3) ? wanted.String(3) : team.Icon,
            Badge = wanted.Has(24) ? wanted.String(24) : team.Badge,
            IconHue = wanted.Has(15) ? wanted.Int(15) : team.IconHue,
            Country = wanted.String(14) is { Length: > 0 } country ? country : team.Country,
            Description = wanted.Has(8) ? wanted.String(8) : team.Description,
            Privacy = wanted.Int(12),
            JoinToken = wanted.Has(11) ? wanted.String(11) : team.JoinToken,
            RequiredRank = hasRequirements ? requirements.Int(1) : team.RequiredRank,
            RequiredVehicles = hasRequirements ? requirements.Int(2) : team.RequiredVehicles,
            RequiredGaragePower = hasRequirements ? requirements.Int(3) : team.RequiredGaragePower,
        };
    }

    public void Join(Request request)
    {
        if (FindTeam(request) is not { } team) return;

        var playerId = request.PlayerId;
        var oldTeam = OwnTeam(request);
        if (oldTeam?.Id != team.Id)
        {
            if (db.LoadMembers(team.Id).Count >= MaxMembers)
            {
                log.Info($"{playerId} can't join {team.Name}, it's full");
                return;
            }
            db.StoreMember(team.Id, playerId, isAdmin: false);
            if (oldTeam is not null) CleanUpAfterLeaving(oldTeam);

            // the game uploads a "waiting for the team" save right after this. with a higher version
            // on our side it gets the stored save back, which already has the team in it.
            if (db.LoadSave(playerId) is { } save)
            {
                var status = save.TeamStatus;
                save.TeamStatus = status.Set(1, Now()).Set(4, status.Int(4) + 1);
                UpdateSave(save, save);
                save.Version++;
                db.StoreSave(save);
            }
            log.Info($"{playerId} joined team {team.Name}");
        }
        else if (IsAdmin(playerId, team))
        {
            // admins can add other players
            foreach (var other in OtherProfiles(request).Take(MaxMembers - db.LoadMembers(team.Id).Count))
                db.StoreMember(team.Id, other, isAdmin: false);
        }

        // the game takes the first team of the list, 46 alone does nothing
        request.Reply
            .Add(47, ToMessage(team))
            .Add(48, team.Id);
    }

    // with other profiles in the request it's an admin kicking them
    public void Leave(Request request)
    {
        if (FindTeam(request) is not { } team)
        {
            request.Reply.Set(45, "");
            return;
        }

        var kicked = OtherProfiles(request).ToList();
        if (kicked.Count == 0)
        {
            if (OwnTeam(request)?.Id != team.Id) return;
            db.DeleteMember(request.PlayerId);
            CleanUpAfterLeaving(team);
            if (db.LoadSave(request.PlayerId) is { } save && UpdateSave(save, save)) db.StoreSave(save);
            log.Info($"{request.PlayerId} left team {team.Name}");
        }
        else if (IsAdmin(request.PlayerId, team))
        {
            foreach (var member in db.LoadMembers(team.Id).Where(m => kicked.Contains(m.PlayerId) && m.PlayerId != team.OwnerId))
            {
                db.DeleteMember(member.PlayerId);
                log.Info($"{request.PlayerId} kicked {member.PlayerId} out of {team.Name}");
            }
        }
        ReplyWithInfo(request, team.Id);
    }

    public void Remove(Request request)
    {
        if (FindTeam(request) is { } team && team.OwnerId == request.PlayerId && !OtherProfiles(request).Any())
        {
            db.DeleteTeam(team.Id);
            log.Info($"{request.PlayerId} deleted team {team.Name}");
            return;
        }
        Leave(request);
    }

    public void SetAdmin(Request request, bool isAdmin)
    {
        if (FindTeam(request) is not { } team || team.OwnerId != request.PlayerId) return;
        foreach (var member in OtherProfiles(request).Append(request.Body.String(6)))
        {
            if (member != team.OwnerId && db.LoadMembership(member)?.TeamId == team.Id)
                db.StoreMember(team.Id, member, isAdmin);
        }
        ReplyWithInfo(request, team.Id);
    }

    public void ShowInfo(Request request)
    {
        if (FindTeam(request) is { } team) ReplyWithInfo(request, team.Id);
    }

    public void List(Request request)
    {
        var ids = request.Body.Strings(48).ToList();
        ReplyWithTeams(request, ids.Count > 0 ? ids.Select(db.LoadTeam).OfType<Team>() : Search().Take(MaxResults));
    }

    public void Recommend(Request request)
    {
        // your own country first, but show the others too, there aren't that many teams
        var teams = Search(onlyJoinable: true)
            .OrderBy(t => !t.Country.Equals(request.Body.String(29), StringComparison.OrdinalIgnoreCase));
        ReplyWithTeams(request, teams.Take(MaxResults));
    }

    public void SearchByName(Request request) =>
        ReplyWithTeams(request, Search(request.Body.Message(46).String(2)).Take(MaxResults));

    public void AdvancedSearch(Request request)
    {
        var wanted = request.Body.Message(46);
        var (min, max) = (wanted.Int(29), wanted.Int(30));
        var country = wanted.String(14);
        var teams = Search(wanted.String(2), onlyJoinable: wanted.Bool(31))
            .Where(t => t.Privacy == 0 || wanted.Bool(32))
            .Where(t => country is "" or "default" || t.Country.Equals(country, StringComparison.OrdinalIgnoreCase))
            .Where(t => db.LoadMembers(t.Id).Count is var members && members >= min && (max == 0 || members <= max));
        ReplyWithTeams(request, teams.Take(MaxResults));
    }

    private IEnumerable<Team> Search(string name = "", bool onlyJoinable = false) => db.LoadTeams()
        .Where(t => t.Name.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase))
        .Where(t => !onlyJoinable || (t.Privacy == 0 && db.LoadMembers(t.Id).Count < MaxMembers));

    public void ShowSeason(Request request)
    {
        var team = OwnTeam(request);
        var end = season.EndFor(db.LoadSave(request.PlayerId));
        var status = new ProtoMessage()
            .Set(1, 1)
            .Set(2, season.Id)
            .Set(3, team is null ? 0f : Trophies(team));
        if (end > 0) status.Set(5, end - season.Length).Set(6, end);
        request.Reply.Set(77, status);
    }

    public List<ProtoMessage> Leaderboard(string? country) => db.LoadTeams()
        .Where(t => country is null || t.Country.Equals(country, StringComparison.OrdinalIgnoreCase))
        .Select(t => (Team: t, Trophies: Trophies(t)))
        .OrderByDescending(x => x.Trophies)
        .Select(x => new ProtoMessage()
            .Set(5, (long)MathF.Round(x.Trophies))
            .Set(10, x.Team.Country)
            .Set(13, x.Trophies)
            .Set(15, x.Team.Id)
            .Set(18, x.Team.Name)
            .Set(20, x.Team.Icon)
            .Set(21, x.Team.IconHue)
            .Set(22, x.Trophies)
            .Set(23, x.Team.Badge))
        .ToList();

    // ---- save files ----

    // puts the player's real team into the save. fields of the team status:
    //   1 joined at   3 meters for the chest   4 number of joins   6 waiting to join or leave   7 waiting for a new team
    public bool UpdateSave(GameSave save, GameSave? stored)
    {
        var teamId = db.LoadMembership(save.PlayerId)?.TeamId ?? "";
        var status = save.TeamStatus;
        var isWaiting = status.Bool(6) || status.Bool(7);
        var hasJoinDate = status.Int(1) != 0;
        if (save.TeamId == teamId && !isWaiting && (hasJoinDate || teamId == "")) return false;

        if (teamId == "") status.Set(1, 0);
        else if (!hasJoinDate) status.Set(1, Now());
        save.TeamId = teamId;
        save.TeamStatus = status
            .Set(4, Math.Max(status.Int(4), stored?.TeamStatus.Int(4) ?? 0))
            .Set(6, false)
            .Set(7, false);
        return true;
    }

    // meters driven for the team chest come with the save, count them and reset the counter
    public bool CollectChestMeters(GameSave save)
    {
        var status = save.TeamStatus;
        var meters = status.Float(3);
        if (meters <= 0.01f || db.LoadMembership(save.PlayerId)?.TeamId is not { } teamId) return false;

        CurrentChest(teamId);
        db.AddChestMeters(teamId, save.PlayerId, meters, MaxChestMeters);
        save.TeamStatus = status.Remove(3);
        return true;
    }

    // a chest takes a week and can be opened for another week, then the next one starts
    private TeamChest CurrentChest(string teamId)
    {
        var chest = db.LoadChest(teamId);
        if (chest is null || Now() >= chest.Ready + Week)
        {
            chest = new TeamChest(Now(), Now() + Week);
            db.StartChest(teamId, chest);
        }
        return chest;
    }

    // ---- helpers ----

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private Team? OwnTeam(Request request) => db.LoadMembership(request.PlayerId) is { } m ? db.LoadTeam(m.TeamId) : null;

    private Team? FindTeam(Request request, string id = "")
    {
        if (id == "") id = request.Body.String(45);
        return id == "" ? OwnTeam(request) : db.LoadTeam(id);
    }

    private bool IsAdmin(string playerId, Team team) =>
        db.LoadMembership(playerId) is { } m && m.TeamId == team.Id && (m.IsAdmin || team.OwnerId == playerId);

    private static IEnumerable<string> OtherProfiles(Request request) =>
        request.Body.Messages(55).Select(p => p.String(1)).Where(id => id != "" && id != request.PlayerId);

    // someone else takes over if the owner left, and empty teams are deleted
    private void CleanUpAfterLeaving(Team team)
    {
        var members = db.LoadMembers(team.Id);
        if (members.Count == 0)
        {
            db.DeleteTeam(team.Id);
        }
        else if (members.All(m => m.PlayerId != team.OwnerId))
        {
            // admins come first in the list
            db.StoreTeam(team with { OwnerId = members[0].PlayerId });
            db.StoreMember(team.Id, members[0].PlayerId, isAdmin: true);
        }
    }

    private void ReplyWithTeams(Request request, IEnumerable<Team> teams)
    {
        foreach (var team in teams) request.Reply.Add(47, ToMessage(team)).Add(48, team.Id);
    }

    private void ReplyWithInfo(Request request, string teamId)
    {
        request.Reply.Set(45, teamId);
        if (db.LoadTeam(teamId) is { } team) request.Reply.Set(46, ToMessage(team));
    }

    // there are no team events here, so trophies are just the points of all members
    private float Trophies(Team team) => db.LoadMembers(team.Id)
        .Select(m => db.LoadSave(m.PlayerId))
        .Sum(s => s is null ? 0f : (s.CupRank + s.SeasonRank) * 1000f);

    private ProtoMessage ToMessage(Team team)
    {
        var members = db.LoadMembers(team.Id);
        var trophies = Trophies(team);

        var chest = CurrentChest(team.Id);
        var chestMessage = new ProtoMessage().Set(1, chest.Start).Set(2, chest.Ready);
        foreach (var (playerId, meters) in db.LoadChestMeters(team.Id))
            chestMessage.Add(3, new ProtoMessage().Set(1, playerId).Set(2, meters));

        var message = new ProtoMessage()
            .Set(1, team.Id)
            .Set(2, team.Name)
            .Set(3, team.Icon);
        foreach (var member in members)
        {
            var save = db.LoadSave(member.PlayerId) ?? GameSave.Unknown(member.PlayerId);
            message.Add(4, save.ToProfile(team.Id, member.IsAdmin));
        }
        foreach (var admin in members.Where(m => m.IsAdmin)) message.Add(6, admin.PlayerId);

        var requirements = new ProtoMessage();
        if (team.RequiredRank > 0) requirements.Set(1, team.RequiredRank);
        if (team.RequiredVehicles > 0) requirements.Set(2, team.RequiredVehicles);
        if (team.RequiredGaragePower > 0) requirements.Set(3, team.RequiredGaragePower);

        return message
            .Set(7, (long)MathF.Round(trophies))
            .Set(8, team.Description)
            .Set(9, 0)
            .Set(11, team.JoinToken)
            .Set(12, team.Privacy)
            .Set(14, team.Country)
            .Set(15, team.IconHue)
            .Set(16, trophies / 1000f)
            .Set(17, 0)
            .Set(21, 0f)
            .Set(23, chestMessage)
            .Set(24, team.Badge)
            .Set(27, team.OwnerId)
            .Set(28, team.Created)
            .Set(33, requirements)
            .Set(34, team.OwnerId);
    }
}

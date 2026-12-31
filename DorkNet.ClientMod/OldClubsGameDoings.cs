// What the clubs menu does in the game. Each request is waited for even when
// the menu closes, can't run twice at once, and always tells how it ended.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DorkNet.ClientMod;

internal sealed partial class OldClubsGame
{
    private const int ByNearby = 0, ByFriends = 1;
    private readonly HashSet<string> _doing = new();

    /// <summary>One request, and what comes of it.</summary>
    /// <param name="ended">Gets the problem, or null and the answer.</param>
    private void Send(string what, Func<object> start, Action<string?, OldAnswer?> ended)
    {
        OldAnswer answer;
        try { answer = new OldAnswer(start()); }
        catch (Exception ex)
        {
            Log(what, ex);
            ended(Trouble, null);
            return;
        }
        OldWaiting.Then(_ui, answer, a =>
        {
            // Nothing may escape from here: others are waiting in the same list.
            try { ended(a is null ? OldClubsHeld.NoAnswer : a.Failed ? Why(a.Problem) : null, a); }
            catch (Exception ex) { Log(what, ex); }
        });
    }

    /// <summary>Starts something unless it is on its way already.</summary>
    /// <returns>What to call once at the end; null if it may not start.</returns>
    private Action<string?>? Begin(string what, Action<string?> done)
    {
        if (!_doing.Add(what)) { done("One moment. The last thing isn't done yet."); return null; }
        return problem => { if (_doing.Remove(what)) done(problem); };
    }

    /// <summary>Does something to a club, then loads the club anew so that
    /// the page is right when it says that it worked.</summary>
    /// <param name="worked">Puts right what is known already.</param>
    /// <param name="refused">What is wrong with an answer that came through all right.</param>
    private void Do(string what, long id, Action<string?> done, Func<object> start, Action? worked = null, bool reload = true, Func<OldAnswer, string?>? refused = null)
    {
        if (Begin(what + " " + id, done) is not { } end) return;
        Send(what, start, (problem, answer) =>
        {
            RenewClub(id); // also after a problem: it may have been done
            if (problem is null && refused is not null) problem = Or(what, Trouble, () => refused(answer!));
            if (problem is not null) { end(problem); return; }
            Attempt(what, worked);
            if (reload) LoadAnew(id, () => end(null));
            else end(null);
        });
    }

    private static void Attempt(string what, Action? act)
    {
        try { act?.Invoke(); }
        catch (Exception ex) { Log(what, ex); }
    }

    private void LoadAnew(long id, Action then) => Send("a club", () => Ask(Clubs, "LJAEPKNEGBN", id, false), (problem, answer) =>
    {
        if (problem is null) Attempt("a club", () => Take(id, answer!));
        then();
    });

    /// <summary>A club's details from an answer, for the page.</summary>
    private bool Take(long id, OldAnswer answer)
    {
        if (answer.As(OldGame.Type(Details_)) is not { } it) return false;
        Put(id, ReadDetails(it));
        return true;
    }

    private void Put(long id, Facts facts)
    {
        if (_held.GetValueOrDefault($"{id} details") is not OldClubsHeld<Facts>) DetailsHeld(id);
        ((OldClubsHeld<Facts>)_held[$"{id} details"]).Put(facts, Now);
    }

    /// <summary>What I am in a club now, until the server says it.</summary>
    private void NowIAm(long id, OldClubsRank me)
    {
        if (Known(id) is { } facts) Put(id, facts with { Club = facts.Club with { Me = me, May = facts.Club.Permissions.GetValueOrDefault(me) } });
    }

    // ── Coming and going ──

    public void Join(long id, Action<string?> done)
    {
        // From the list of invites the club itself may not be there yet.
        var facts = Known(id);
        var me = facts?.Club.Me ?? RankOf(id, Me) ?? OldClubsRank.None;
        Do("joining", id, done, () => facts is { Club.ForCreator: true } ? Ask(Clubs, "BDJCLAGIHBN", (int)facts.Creator)
            : Ask(Clubs, me == OldClubsRank.Invited ? "NHBCDFAODEG" : "OKIFPICJNBN", id));
    }

    public void Decline(long id, Action<string?> done) => Do("declining", id, done, () => Ask(Clubs, "LKFFPCLEABJ", id), () => NowIAm(id, OldClubsRank.None));

    public void Leave(long id, Action<string?> done)
    {
        var facts = Known(id);
        Do("leaving", id, done, () => facts is { Club.ForCreator: true } ? Ask(Clubs, "LPFOPPHGDHG", (int)facts.Creator) : Ask(Clubs, "LHFADJKPHAJ", id), () => NowIAm(id, OldClubsRank.None));
    }

    public void Visit(long id, Action<string?> done)
    {
        const int fromClubPage = 30;
        if (Known(id) is not { } facts) { done(Trouble); return; }
        if (Begin("visiting", done) is not { } end) return;
        // It answers once one is there, and going there can take a while.
        Send("visiting", () => OldGame.Call(Service("DIELEEMOKKP"), "RunGoToClubhousePromise", facts.It, fromClubPage) ?? throw new InvalidOperationException("no way there"),
            (problem, _) => end(problem == OldClubsHeld.NoAnswer ? null : problem));
    }

    /// <summary>A service the game keeps in its container, by its interface.</summary>
    private static object Service(string type)
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type(type)).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException($"there is no {type} yet");
    }

    public void Share(long id, Action<string?> done)
    {
        const int club = 3;
        if (Known(id) is not { } facts) { done(Trouble); return; }
        if (Begin("sharing", done) is not { } end) return;
        Send("sharing", () => OldGame.Call(OldGame.Static("RecRoom.Sharing.LinkManager", "get_Instance")!, "CreateAndShare", club, false, facts.It)!, (problem, _) => end(problem));
    }

    public void SetHome(long id, bool on, Action<string?> done) => Do("the home club", id, done, () => Ask(Clubs, "JOPMBFIFFBB", on ? Maybe(typeof(long), id) : None(typeof(long))), () =>
    {
        if (on && Known(id) is { } facts) HomeHeld().Put(facts, Now);
        else HomeHeld().Change(all => all.Clear());
        _pages.Clear();
    }, false);

    // ── People ──

    public void Invite(long id, long player, Action<string?> done) =>
        Do("inviting", id, done, () => Ask(Clubs, "NLMHLDHJGPG", id, (int)player, (int)OldClubsRank.Member), reload: false);

    public void InviteFriends(long id, Action<string?> done)
    {
        var problem = "";
        // The game leaves out juniors here as well.
        InviteAll(id, Around(OldClubsFrom.Friends, ref problem)?.Where(p => !p.Junior), ByFriends, "There are no friends who can be invited :(", done);
    }

    public void InviteNearby(long id, Action<string?> done)
    {
        if (!Or("the room", false, () => OldGame.Static("RecNet.Matchmaking", "JHCBBGAFJEB") is { } here && Yes(here, "JILPHFMHHOD")))
        {
            done("You can only invite all nearby players to a club in a private room.");
            return;
        }
        var problem = "";
        InviteAll(id, Around(OldClubsFrom.Nearby, ref problem)?.Where(p => !p.Junior), ByNearby, "There are no nearby players who can be invited :(", done);
    }

    private void InviteAll(long id, IEnumerable<OldPlayer>? players, int how, string nobody, Action<string?> done)
    {
        var ids = players?.Select(p => (int)p.Id).ToArray() ?? Array.Empty<int>();
        if (ids.Length == 0) { done(players is null ? Trouble : nobody); return; }
        if (Begin("inviting many " + id, done) is not { } end) return;
        // An invite takes the place of what someone is in the club, so nobody
        // who is in it may get one.
        NotMembers(id, ids.ToHashSet(), null, 0, (problem, left) =>
        {
            if (problem is not null || left.Count == 0) end(problem ?? nobody);
            else Do("inviting everyone", id, end, () => Ask(Clubs, "BKCCDIFNLDH", id, OldGame.List(left.ToArray()), how), reload: false);
        });
    }

    /// <summary>Takes the members of a club out of some players, a part of the
    /// members at a time.</summary>
    private void NotMembers(long id, HashSet<int> players, string? next, int parts, Action<string?, HashSet<int>> then)
    {
        const int each = 100, mostParts = 20;
        Send("who is a member", () => Ask(Clubs, "PGMGPEKCNJP", id, null, Sorted(OldClubsPeopleSort.Default, Order_), None(OldGame.Type(Rank_)), Maybe(typeof(int), each), next), (problem, answer) =>
        {
            string? after = null;
            if (problem is null) problem = Or<string?>("who is a member", Trouble, () =>
            {
                var found = answer!.As(OldGame.Type("MBMNHFAPFCJ")) ?? throw new InvalidOperationException("no members came");
                foreach (var mate in OldGame.Items(OldGame.Call(found, "GGEIFLBLION")).Select(ReadMate))
                    if (mate.Rank is OldClubsRank.Banned or >= OldClubsRank.Member) players.Remove((int)mate.Id);
                after = OldGame.Call(found, "LNMEFMLJGDG") as string;
                return null;
            });
            if (problem is null && !string.IsNullOrEmpty(after) && after != next && parts < mostParts) NotMembers(id, players, after, parts + 1, then);
            else then(problem, players);
        });
    }

    /// <summary>Takes someone out of the lists of a club at once: their
    /// buttons would still be there while the lists load.</summary>
    private void TakeOut(long id, string list, Func<Mate, bool> whom)
    {
        foreach (var (key, held) in _held)
            if (key.StartsWith($"{id} {list} ", StringComparison.Ordinal) && held is OldClubsHeld<Mate> mates) mates.Change(all => all.RemoveAll(m => whom(m)));
    }

    public void Answer(long id, long player, bool accept, Action<string?> done) =>
        Do("answering", id, done, () => Ask(Clubs, accept ? "KJPGAENKNGK" : "KAICBLIJEOH", id, (int)player), () => TakeOut(id, "requests", m => m.Id == player));

    public void AnswerAll(long id, bool accept, Action<string?> done)
    {
        const int each = 100;
        if (Begin("answering " + id, done) is not { } end) return;
        Next(new());

        // As many at a time as fit into a request, until nobody is left.
        void Next(HashSet<int> before) => Send("all requests", () => AskRequests(id, "", OldClubsPeopleSort.Oldest, each, null), (problem, answer) =>
        {
            if (problem is not null) { End(problem); return; }
            var ids = Or("all requests", Array.Empty<int>(), () => ReadRequests(answer!).Item1.Select(m => (int)m.Id).ToArray());
            if (ids.Length == 0) { End(null); return; }
            if (ids.All(before.Contains)) { End(Trouble); return; } // it says yes and does nothing
            Send("answering all", () => Ask(Clubs, accept ? "GOIDOCDNMNN" : "GNONPDIFKME", id, Game.As(OldGame.List(ids), OldGame.ListOf(typeof(int), "IEnumerable"))), (failed, _) =>
            {
                if (failed is not null) { End(failed); return; }
                TakeOut(id, "requests", m => ids.Contains((int)m.Id));
                before.UnionWith(ids);
                Next(before);
            });
        });

        void End(string? problem)
        {
            RenewClub(id);
            LoadAnew(id, () => end(problem));
        }
    }

    public void SetRank(long id, long player, OldClubsRank rank, Action<string?> done)
    {
        // The game asks a co-owner first, with an invite.
        var asks = rank == OldClubsRank.CoOwner;
        Do("changing a rank", id, done, () => Ask(Clubs, asks ? "NLMHLDHJGPG" : "NAAPINHLGEE", id, (int)player, (int)rank), () =>
        {
            if (asks) return;
            foreach (var (key, held) in _held)
                if (key.StartsWith($"{id} members ", StringComparison.Ordinal) && held is OldClubsHeld<Mate> mates)
                    mates.Change(all => { var i = all.FindIndex(m => m.Id == player); if (i >= 0) all[i] = all[i] with { Rank = rank }; });
        });
    }

    public void Remove(long id, long player, Action<string?> done) =>
        Do("removing", id, done, () => Ask(Clubs, "DIFADJPBINN", id, (int)player), () => TakeOut(id, "members", m => m.Id == player));

    public void SetBanned(long id, long player, bool on, Action<string?> done) => Do("banning", id, done, () => Ask(Clubs, on ? "GGMMBBBBHEP" : "FDEJBJAEJPB", id, (int)player), () =>
    {
        TakeOut(id, on ? "members" : "bans", m => m.Id == player);
        RankHeld(id, player).Put(new(player, on ? OldClubsRank.Banned : OldClubsRank.None, null), Now);
    });

    // ── Announcements and events ──

    public void MarkRead(long id, long news)
    {
        if (NewsHeld(id).Items?.Find(n => n.News.Id == news) is not { News.Unread: true }) return;
        Send("marking as read", () => Ask(Clubs, "NEAJDAOHHLL", id, news), (_, _) => _unread.Remove(id));
        NewsHeld(id).Change(all =>
        {
            var i = all.FindIndex(n => n.News.Id == news);
            all[i] = all[i] with { News = all[i].News with { Unread = false } };
        });
    }

    public void Publish(long id, OldClubsNews news, Action<string?> done)
    {
        if (!Or("chat", true, () => OldGame.Static("PlatformManager", "get_Instance") is not { } platform || OldGame.Get(platform, "ChatAllowed") is not false))
        {
            done("Chat is turned off for this account, so it can't write announcements.");
            return;
        }
        Do("an announcement", id, done, () =>
        {
            var request = Activator.CreateInstance(OldGame.Type("IKMMOCKDKAF+NFACBGLHIPC"))!;
            OldGame.Call(request, "DEOHNFKPNPL", id);
            OldGame.Call(request, "NCMFODNJCFH", news.Id);
            OldGame.Call(request, "KNAPAOAAPKJ", news.Title);
            OldGame.Call(request, "ACFKIPGBOPE", news.Body);
            OldGame.Call(request, "CHJOPDPNDPE", news.Picture ?? "DefaultClubImage2k.jpg");
            OldGame.Call(request, "BANBOPENDOC", Leads(news));
            return news.Id == 0 ? Ask("KPNCGDDBMHL", "JAHHBMCABNL", request, false, false, false) : Ask(Clubs, "GHFAFMKHLCN", request);
        });
    }

    /// <summary>What an announcement leads to, in the game's words.</summary>
    private static object? Leads(OldClubsNews news)
    {
        if (!TargetNames.TryGetValue(news.Link, out var name) || news.Target.Length == 0) return OldGame.Static("JDPPAFLFNBD+MetaData", "OJONNLHFKNA", 0, "{}");
        object target = news.Link != OldClubsLink.Code && long.TryParse(news.Target, out var number) ? number : news.Target;
        return OldGame.Static("JDPPAFLFNBD+MetaData", "OJONNLHFKNA", (int)news.Link, JsonSerializer.Serialize(new Dictionary<string, object> { [name] = target }));
    }

    public void Delete(long id, long news, Action<string?> done) =>
        Do("deleting an announcement", id, done, () => Ask(Clubs, "GIAOINPGDOP", id, news), () => NewsHeld(id).Change(all => all.RemoveAll(n => n.News.Id == news)));

    public void CheerPhoto(string photo, Action<string?> done)
    {
        if (!long.TryParse(photo, out var id)) { done("This photo isn't there anymore."); return; }
        if (Begin("cheering", done) is not { } end) return;
        Send("cheering", () => Ask(PhotoService, "BMMDHMCFPLD", id, true), (problem, _) =>
        {
            if (problem is null) CheeredHeld(id).Put(new(true), Now);
            end(problem);
        });
    }

    public void RemoveEvent(long id, string happening, Action<string?> done)
    {
        const long unchanged = 5;
        if (EventsHeld(id).Items?.Find(e => e.Id.ToString() == happening) is not { } it) { done("This event isn't there anymore."); return; }
        Do("removing an event", id, done, () => Ask(EventService, "JLHJHGANFDM", it.It, None(typeof(long))), () => EventsHeld(id).Change(all => all.Remove(it)), false,
            answer => answer.As(OldGame.Type("PHHAKLPGNGC")) is { } result && Long(result, "OPFOEKEJILM") is 0 or unchanged ? null : Trouble);
    }

    // ── Settings ──

    /// <summary>A change that the server answers with the club as it is then.</summary>
    private void Edit(string what, long id, Action<string?> done, Func<Facts, object> start)
    {
        if (Known(id) is not { } facts) { done(Trouble); return; }
        if (Begin("editing " + id, done) is not { } end) return;
        Send(what, () => start(facts), (problem, answer) =>
        {
            var there = false;
            if (problem is null) Attempt(what, () => there = Take(id, answer!));
            Renew("mine");
            Renew("created");
            if (problem is not null || there && Known(id)?.Club.Me == facts.Club.Me) end(problem);
            else LoadAnew(id, () => end(null)); // the answer was without the club, or without what I am in it
        });
    }

    /// <summary>The game sends these three together; one left out would be emptied.</summary>
    private void EditWords(long id, Action<string?> done, Func<OldClub, OldClub> change) => Edit("a club's name and description", id, done, facts =>
    {
        var club = change(facts.Club);
        return Ask(Clubs, "MOKAIOKEOAA", MainInfo(id, club.Name, club.Description, club.Category));
    });

    private static object MainInfo(long id, string name, string description, string category)
    {
        var info = Activator.CreateInstance(OldGame.Type("IKMMOCKDKAF+GLKABLBPMIB"))!;
        OldGame.Call(info, "DEOHNFKPNPL", id);
        OldGame.Call(info, "OPLABELEOPC", name);
        OldGame.Call(info, "LEKLCHJCEOK", description);
        OldGame.Call(info, "COADGPGOLPG", category);
        return info;
    }

    public void SetName(long id, string name, Action<string?> done) => EditWords(id, done, c => c with { Name = name });
    public void SetDescription(long id, string text, Action<string?> done) => EditWords(id, done, c => c with { Description = text });
    public void SetCategory(long id, string category, Action<string?> done) => EditWords(id, done, c => c with { Category = category });

    /// <summary>These four go together as well.</summary>
    private void EditWays(long id, Action<string?> done, Func<OldClub, OldClub> change) => Edit("a club's settings", id, done, facts =>
    {
        var club = change(facts.Club);
        var ways = Activator.CreateInstance(OldGame.Type("IKMMOCKDKAF+MPODAECMFGN"))!;
        OldGame.Call(ways, "DEOHNFKPNPL", id);
        OldGame.Call(ways, "KOAGOOPEPDJ", club.Public ? 1 : 0);
        OldGame.Call(ways, "BGCCHDNPBLD", (int)club.Joining);
        OldGame.Call(ways, "KEODHNDHPOP", facts.Juniors);
        var tags = Activator.CreateInstance(OldGame.ListOf(typeof(string)))!;
        foreach (var tag in club.Tags) OldGame.Call(tags, "Add", tag);
        OldGame.Call(ways, "GNDHKPLHABI", tags);
        return Ask(Clubs, "DFBHBCLJJKA", ways);
    });

    public void SetTags(long id, IReadOnlyList<string> tags, Action<string?> done) => EditWays(id, done, c => c with { Tags = tags });
    public void SetPublic(long id, bool on, Action<string?> done) => EditWays(id, done, c => c with { Public = on, Joining = on ? c.Joining : OldClubsJoining.InviteOnly });
    public void SetJoining(long id, OldClubsJoining who, Action<string?> done) => EditWays(id, done, c => c with { Joining = who });

    public void ChangePicture(long id, int place, string photo, Action<string?> done) => SetPicture(id, place, photo, done);
    public void ClearPicture(long id, int place, Action<string?> done) => SetPicture(id, place, null, done);

    private void SetPicture(long id, int place, string? photo, Action<string?> done) => Edit("a club's picture", id, done,
        _ => place == 0 ? Ask(Clubs, "BLEDOCHHHJM", id, photo) : Ask(Clubs, "AKJJLMLPBKN", id, place - 1, photo));

    public void SetMinLevel(long id, int level, Action<string?> done) => Edit("a club's level", id, done, _ => Ask(Clubs, "AOAFDLMFCGB", id, level));
    public void SetChat(long id, bool on, Action<string?> done) => Edit("a club's chat", id, done, _ => Ask(Clubs, "MEPEAAJOGLP", id, on));

    public void SetPermissions(long id, OldClubsRank rank, OldClubsMay may, Action<string?> done) => Edit("a club's permissions", id, done, _ =>
    {
        var rights = Activator.CreateInstance(OldGame.Type("MMOCDPPONNG"))!;
        OldGame.Call(rights, "DEOHNFKPNPL", id);
        OldGame.Call(rights, "FJBNJANODMM", (int)rank);
        foreach (var right in Rights) OldGame.Call(rights, right.Set, may.HasFlag(right.May));
        return Ask(Clubs, "HDDNEPNKCIK", rights);
    });

    public void SetClubhouse(long id, string? room, Action<string?> done) =>
        Edit("a clubhouse", id, done, _ => Ask(Clubs, "KHJKBAEPOFO", id, room is null ? None(typeof(long)) : Maybe(typeof(long), long.Parse(room))));

    public void DeleteClub(long id, Action<string?> done)
    {
        if (Known(id) is not { } facts) { done(Trouble); return; }
        Do("deleting a club", id, done, () => Ask(Clubs, "MACDNDJNODA", id, facts.Club.Name), () =>
        {
            foreach (var list in new[] { "mine", "created" }) (_held.GetValueOrDefault(list) as OldClubsHeld<Facts>)?.Change(all => all.RemoveAll(c => c.Club.Id == id));
            foreach (var key in _held.Keys.Where(k => k.StartsWith($"{id} ", StringComparison.Ordinal)).ToList()) _held.Remove(key);
        }, false);
    }

    public void ShowRules() => Attempt("the rules", () => OldGame.Static("HKFMFPEDLGG", "KKKEMHJJMMO", true));

    public void Create(string name, string description, string category, Action<long, string?> done)
    {
        long made = 0;
        if (Begin("creating", problem => done(made, problem)) is not { } end) return;
        Send("creating a club", () => Ask(Clubs, "HGHKGJCMJPH", MainInfo(0, name, description, category)), (problem, answer) =>
        {
            Renew("mine");
            Renew("created");
            if (problem is null) Attempt("creating a club", () =>
            {
                if (answer!.As(OldGame.Type(Details_)) is not { } it) return;
                var facts = ReadDetails(it);
                made = facts.Club.Id;
                Put(made, facts);
            });
            end(problem ?? (made == 0 ? "The club was created, but it couldn't be opened. Look in My Clubs." : null));
        });
    }
}

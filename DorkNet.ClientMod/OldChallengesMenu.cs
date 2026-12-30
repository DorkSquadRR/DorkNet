// Challenges on the old watch: what a new player can do first, the
// limited-time event, choosing a reward, and rewards for bringing friends.
//
// Built like the game's own old checklist page, which still has the daily and
// weekly challenges: the same four tabs, bars that fill up, and the reward in
// a column at the right.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldChallengesMenu : OldMenu
{
    private const float TabTall = 80, Line = 12;
    private const int Rows = 5, Filled = 0x0086FF;
    /// <summary>What the name of a picture begins with that only the game can draw.</summary>
    internal const string Drawn = "drawn:";

    private readonly IOldChallengesData _data;
    private string _busy = "", _searched = "";
    private bool _chose;

    public OldChallengesMenu(IOldChallengesData data) => _data = data;

    /// <param name="arg">new-player, event, event:rooms, event:bonus, event:items,
    /// event:boost, event:info, reward, referral, referral:friends; or nothing
    /// for what matters most now.</param>
    protected override string Start(string arg)
    {
        (_busy, _searched, _chose) = ("", "", false);
        B.SetField("search", "");
        return arg switch
        {
            "new-player" or "reward" or "referral" or "referral:friends" => arg,
            "event" or "event:rooms" or "event:bonus" or "event:items" or "event:boost" or "event:info" => arg,
            _ => "first",
        };
    }

    protected override void Closed()
    {
        if (View.StartsWith("reward", StringComparison.Ordinal) && !_chose && _data.Pick is not null) _data.TakeAny();
        _data.Close();
    }

    protected override void Draw(Box all)
    {
        if (View == "first") Settle();
        switch (View)
        {
            case "reward" or "reward:double": Pick(all); return;
            case "referral" or "referral:friends" or "referral:promotion" or "referral:verify": Referral(all); return;
        }
        if (View.StartsWith("task ", StringComparison.Ordinal)) { Task(all, int.Parse(View[5..])); return; }
        if (View.StartsWith("event:", StringComparison.Ordinal)) { EventPart(all); return; }

        Title("Challenges");
        TopTabs(all.Top(TabTall));
        var body = all.Below(TabTall, 14);
        if (View == "new-player") NewPlayer(body);
        else if (View == "event") Event(body);
        else Middle(body, "Loading your challenges…");
    }

    /// <summary>An event comes first, then the new player's own list, then
    /// the daily one: the order the game itself goes by.</summary>
    private void Settle()
    {
        if (!_data.EventKnown && _data.Problem("event") is null) return;
        Go(_data.Event is not null ? "event" : _data.HasNewPlayer ? "new-player" : "event");
    }

    // ── What the views share ──

    private void TopTabs(Box row)
    {
        var tabs = new List<(string Name, string View, Action Press)> { ("Limited Time", "event", () => Go("event")) };
        if (_data.HasNewPlayer) tabs.Add(("New Player", "new-player", () => Go("new-player")));
        tabs.Add(("Daily", "daily", _data.OpenDaily));
        tabs.Add(("Weekly", "weekly", _data.OpenWeekly));
        for (var i = 0; i < tabs.Count; i++)
            B.Key("tab " + tabs[i].View, row.Part(i, tabs.Count), tabs[i].Name, tabs[i].Press, tabs[i].View == View ? OldPaint.Main : OldPaint.Go);
    }

    /// <summary>A picture; the game itself draws what has none of its own,
    /// such as a hat or a skin.</summary>
    private void Image(string id, Box at, string? picture)
    {
        if (picture is null) { B.Icon(id + " gift", at.Inset(at.W * 0.15f, at.H * 0.15f), OldCodesMenu.Gift); return; }
        if (picture.StartsWith(Drawn, StringComparison.Ordinal)) _data.Paint(B.Place(id + " drawn", at), picture);
        else B.Picture(id, at, picture);
    }

    /// <summary>A plate that fills up from the left, like the old checklist's.</summary>
    private void Bar(string id, Box at, float share)
    {
        if (share > 0.005f) B.Panel(id + " filled", at with { W = at.W * Math.Min(share, 1) }, Filled, 0.5f);
        B.Panel(id, at);
    }

    /// <summary>Loading, or what went wrong with a way to try again.</summary>
    private void Waiting(Box at, string what, string loading)
    {
        if (_data.Problem(what) is not { } problem) { Middle(at, loading); return; }
        Middle(at with { H = at.H * 0.55f }, problem);
        B.Key("again", new Box(at.X + (at.W - 340) / 2, at.Y + at.H * 0.6f, 340, 84), "Try Again", () => _data.Reload(what), OldPaint.Main, icon: OldIcons.Refresh);
    }

    /// <summary>Nothing here now; the daily challenges always have something.</summary>
    private void Nothing(Box at, string text)
    {
        Middle(at with { H = at.H * 0.55f }, text);
        B.Key("see daily", new Box(at.X + (at.W - 460) / 2, at.Y + at.H * 0.6f, 460, 84), "Daily Challenges", _data.OpenDaily, OldPaint.Main);
    }

    private void Do(string what, Action<Action<string?>> act, string done)
    {
        if (_busy.Length > 0) return;
        _busy = what;
        act(problem =>
        {
            _busy = "";
            if ((problem ?? done) is { Length: > 0 } says) Say(says);
        });
    }

    internal static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 86400d * 999));
        var clock = $"{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
        if (t.TotalHours < 1) return $"{t.Minutes}:{t.Seconds:00}";
        return t.Days == 0 ? clock : $"{t.Days} {(t.Days == 1 ? "day" : "days")} {clock}";
    }

    private static string Times(float times) => times.ToString("0.#") + "x";

    // ── New player ──

    private void NewPlayer(Box all)
    {
        if (!_data.HasNewPlayer) { Nothing(all, "You've finished the new player challenges."); return; }
        if (_data.NewPlayer is not { } tasks) { Waiting(all, "new-player", "Loading your challenges…"); return; }
        if (tasks.Count == 0 || tasks.All(t => t.Done)) { Nothing(all, "Challenges complete!"); return; }

        const int rows = 6;
        const float picture = 96, button = 170;
        var head = all.Top(60);
        var last = head.End(button);
        var set = last with { X = last.X - Gap - 170, W = 170 };
        var each = set with { X = set.X - 130, W = 120 };
        var many = tasks.Count > rows;
        B.Word("how", head.Left(each.X - head.X - 20), "Finish every part of a set for its big reward!", 30, shrink: 22);
        B.Word("reward head", each, "Reward", 26, OldWatchUi.Align.Middle, color: OldPaint.Heading);
        B.Word("set head", set, "For the set", 26, OldWatchUi.Align.Middle, color: OldPaint.Heading);

        var list = many ? all.Below(60, 6).Above(62, Line) : all.Below(60, 6);
        var page = many ? Pages("tasks", all.Foot(62), tasks.Count, rows) : 0;
        for (var i = 0; i < rows && page * rows + i < tasks.Count; i++)
        {
            var task = tasks[page * rows + i];
            var id = "task " + task.Id;
            var row = list.Row(i, rows, Line);
            Bar(id + " bar", row, task.Done ? 1 : (task.Part - 1f) / Math.Max(1, task.Parts));
            var words = row with { X = row.X + 25, W = each.X - row.X - 45 };
            B.Word(id + " set", words with { Y = row.Y + 5, H = row.H * 0.38f }, task.Parts > 1 ? $"{task.Set} (part {task.Part} of {task.Parts})" : task.Set, 24, shrink: 20, color: OldPaint.Heading);
            B.Word(id + " text", words with { Y = row.Y + row.H * 0.45f, H = row.H * 0.5f }, task.Text, 32, shrink: 22);
            var side = Math.Min(picture, row.H - 12);
            if (task.Reward is not null) Image(id + " reward", Square(each, row, side), task.Reward);
            if (task.SetReward is not null) Image(id + " set reward", Square(set, row, side), task.SetReward);
            var key = last with { Y = row.Y + (row.H - 64) / 2, H = 64, W = button - 14 };
            if (task.Done) B.Word(id + " done", key, "Done!", 32, OldWatchUi.Align.Middle, color: OldPaint.Heading);
            else B.Key(id, key, "Details", () => Enter(id), OldPaint.Go, 30);
        }
    }

    private static Box Square(Box column, Box row, float side) => new(column.X + (column.W - side) / 2, row.Y + (row.H - side) / 2, side, side);

    private void Task(Box all, int id)
    {
        Title("Challenge");
        if (_data.NewPlayer?.FirstOrDefault(t => t.Id == id) is not { } task) { Middle(all, "This challenge is done. Go back for the next one."); return; }

        var body = all.Above(84);
        var steps = task.Steps.Count > 1;
        var left = steps ? body.Left(680) : body;
        B.Word("set", left.Top(40), task.Parts > 1 ? $"{task.Set} (part {task.Part} of {task.Parts})" : task.Set, 30, shrink: 22, color: OldPaint.Heading);
        B.Word("text", left.Below(40, 0).Top(110), task.Text, 44, wrap: true, shrink: 30);
        var under = left.Below(150, 10);
        var rewards = under.Foot(130);
        under = under.Above(130, 20);
        if (task.Tip is not null)
        {
            var wide = Math.Min(under.W, 400);
            var tip = under.Top(Math.Min(wide * 9 / 16, under.H * 0.5f));
            Image("tip", tip.Left(tip.H * 16 / 9), task.Tip);
            under = under.Below(tip.H, 16);
        }
        B.Word("help", under, task.Help, 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
        Prize("reward", rewards.Part(0, 2), "Reward", task.Reward, "x1");
        Prize("set reward", rewards.Part(1, 2), "For the set", task.SetReward, "x1");

        if (steps)
        {
            var list = body.RightOf(680, 40);
            B.Panel("steps", list);
            var inside = list.Inset(24, 18);
            var tall = Math.Min(84, (inside.H + 8) / task.Steps.Count);
            for (var i = 0; i < task.Steps.Count; i++)
            {
                var row = inside with { Y = inside.Y + i * tall, H = tall - 8 };
                var now = i == task.Part - 1 && !task.Steps[i].Done;
                B.Word("step " + i, row.LeftOf(90, 10), $"{i + 1}. {task.Steps[i].Text}", now ? 30 : 26, wrap: true, shrink: 20, color: now ? OldPaint.Heading : OldPaint.White);
                B.Word("step says " + i, row.End(90), task.Steps[i].Done ? "Done" : now ? "Now" : "", 26, OldWatchUi.Align.Right, color: OldPaint.Heading);
            }
        }

        var keys = all.Foot(84);
        if (task.CanSkip)
            B.Key("skip", keys.Left(260), "Skip", () => Confirm($"Skip this challenge?\n{task.Text}", "Skip",
                () => Do("skip", done => _data.Skip(task.Id, problem => { done(problem); if (problem is null) Back(); }), "Skipped.")), usable: _busy.Length == 0);
        if (task.Place is { } place) B.Key("place", keys.End(460), place.Name, () => OldMenus.Open(place.Menu, place.Arg), OldPaint.Main);
    }

    private void Prize(string id, Box at, string name, string? picture, string count)
    {
        if (picture is null) return;
        B.Panel(id + " plate", at);
        Image(id + " picture", at.Inset(12, 12).Left(at.H - 24), picture);
        var words = at.RightOf(at.H - 12, 20).LeftOf(0, 12);
        B.Word(id + " name", words.Row(0, 2, 0), name, 28, shrink: 20);
        B.Word(id + " count", words.Row(1, 2, 0), count, 34);
    }

    // ── The event ──

    private const string NoEvent = "There's no limited-time event right now.\nCheck back in the future for more limited time challenges!";

    private void Event(Box all)
    {
        if (_data.Event is not { } now)
        {
            if (_data.EventKnown) Nothing(all, NoEvent);
            else Waiting(all, "event", "Looking for an event…");
            return;
        }
        if (now.Phase == OldChallengesPhase.Ended) { Nothing(all, $"{now.Name} has ended.\nCheck back in the future for more limited time challenges!"); return; }

        var head = all.Top(84);
        B.Word("event", head.LeftOf(300, 20).Top(46), now.Name, 40, shrink: 26);
        B.Word("event says", head.LeftOf(300, 20).Foot(36), Says(now), 26, shrink: 20);
        B.Word("xp", head.End(300).Top(46), $"{now.Xp:N0} XP", 40, OldWatchUi.Align.Right, shrink: 26);
        B.Word("xp says", head.End(300).Foot(36), "earned so far", 26, OldWatchUi.Align.Right);

        var foot = all.Foot(62);
        var keys = all.Above(62, 14).Foot(70);
        var list = all.Below(84, Line) with { H = keys.Y - all.Y - 84 - Line - 22 };
        Track(list, foot, now);
        EventKeys(keys, now);

        var time = foot.LeftOf(300, 30);
        var left = $"{(now.Phase == OldChallengesPhase.Collecting ? "Time left to collect" : "Time left")}: {Time(now.SecondsLeft)}";
        if (now.Phase != OldChallengesPhase.Completed || now.SecondsLeft > 0)
        {
            Bar("time", time.Inset(0, 6), now.TimeShare);
            B.Word("time left", time.Inset(25, 6), left, 30, shrink: 22);
        }
    }

    private static string Says(OldChallengesEvent now) => now.Phase switch
    {
        OldChallengesPhase.Collecting => now.Shop.Id.Length > 0 ? "The event is over. Claim your rewards and spend your credits before time runs out." : "The event is over. You can still claim any unlocked rewards!",
        OldChallengesPhase.Completed when now.Rewards?.Any(r => r.Again) == true => "You completed the event! Keep earning XP to collect bonus rewards.",
        OldChallengesPhase.Completed => "Congratulations! You've completed this event.",
        _ when now.Daily is { } daily && daily.Used < daily.Minutes => $"Play public rooms to earn XP: {Times(daily.Times)} as much for {daily.Minutes - daily.Used} more minutes today.",
        _ => "Play public rooms to earn XP and unlock rewards.",
    };

    /// <summary>The rewards in the order they unlock; the big one stays in
    /// sight in the column at the right.</summary>
    private void Track(Box list, Box foot, OldChallengesEvent now)
    {
        if (now.Rewards is not { } rewards) { Waiting(list, "event", "Loading your rewards…"); return; }
        if (rewards.Count == 0) { Middle(list, "This event has no rewards."); return; }

        var bars = list;
        if (rewards.FirstOrDefault(r => r.Main) is { } main)
        {
            bars = list.LeftOf(220, 24);
            var column = list.End(220);
            B.Panel("main", column);
            var inside = column.Inset(14, 12);
            B.Word("main head", inside.Top(40), "Grand Prize", 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
            var side = Math.Min(inside.W, inside.H - 40 - 150);
            Image("main picture", new(inside.X + (inside.W - side) / 2, inside.Y + 50, side, side), main.Picture);
            var under = inside.Below(50 + side, 8);
            B.Word("main name", under.Above(40, 0), main.Name, 28, OldWatchUi.Align.Middle, wrap: true, shrink: 20);
            B.Word("main says", under.Foot(40), main.State switch { OldChallengesClaim.Claimed => "Claimed", OldChallengesClaim.Ready => "Unlocked!", _ => $"at {main.Need:N0} XP" }, 26, OldWatchUi.Align.Middle, shrink: 20);
        }
        RewardRows(bars, foot, rewards, "XP", "claim", "Reward claimed! Close the menu to open your gift box.", (reward, done) => _data.Claim(reward.Index, reward.Again, done));
    }

    /// <summary>Opens on the page where there is something to do.</summary>
    private int PageOf(IReadOnlyList<OldChallengesReward> rewards)
    {
        for (var i = 0; i < rewards.Count; i++) if (rewards[i].State != OldChallengesClaim.Claimed) return i / Rows;
        return 0;
    }

    private readonly Dictionary<string, int> _page = new();

    private void RewardRows(Box list, Box foot, IReadOnlyList<OldChallengesReward> rewards, string unit, string id, string done, Action<OldChallengesReward, Action<string?>> claim, Action? instead = null)
    {
        var page = Turn("rewards", foot, rewards.Count, Rows, PageOf(rewards));
        for (var i = 0; i < Rows && page * Rows + i < rewards.Count; i++)
        {
            var reward = rewards[page * Rows + i];
            var name = $"{id} {reward.Index}{(reward.Again ? " again" : "")}";
            var row = list.Row(i, Rows, Line);
            Bar(name + " bar", row, reward.State != OldChallengesClaim.Locked ? 1 : reward.Have / (float)Math.Max(1, reward.Need));
            var side = row.H - 10;
            Image(name + " picture", new(row.X + 12, row.Y + 5, side, side), reward.Picture);
            var end = row.End(190).Inset(10, (row.H - Math.Min(row.H - 6, 62)) / 2);
            var says = row.LeftOf(205, 0).End(230);
            var words = row with { X = row.X + side + 34, W = says.X - row.X - side - 50 };
            if (reward.Again)
            {
                B.Word(name + " name", words.Top(row.H * 0.54f), reward.Name, 32, shrink: 22);
                B.Word(name + " again", words with { Y = row.Y + row.H * 0.54f, H = row.H * 0.4f }, "Bonus reward, again and again", 24, shrink: 20, color: OldPaint.Heading);
            }
            else B.Word(name + " name", words, reward.Name, 32, wrap: true, shrink: 22);
            B.Word(name + " says", says, $"{Math.Min(reward.Have, reward.Need):N0}/{reward.Need:N0} {unit}", 28, OldWatchUi.Align.Right, shrink: 20);
            if (reward.State == OldChallengesClaim.Claimed) B.Word(name + " done", end, "Claimed", 28, OldWatchUi.Align.Middle, color: OldPaint.Heading);
            else if (reward.State == OldChallengesClaim.Ready)
                B.Key(name, end, _busy == name ? "Claiming…" : "Claim", instead ?? (() => Do(name, end => claim(reward, end), done)), OldPaint.Main, 30, usable: _busy.Length == 0);
            else B.Icon(name + " locked", new(end.X + (end.W - 44) / 2, row.Y + (row.H - 44) / 2, 44, 44), OldIcons.Lock);
        }
    }

    /// <summary>Pages that don't have to begin with the first.</summary>
    private int Turn(string id, Box row, int count, int perPage, int start)
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var key = View + id;
        var page = Math.Clamp(_page.GetValueOrDefault(key, start), 0, pages - 1);
        if (pages == 1) return 0;
        var at = row.End(300);
        if (page > 0) B.Key(id + " back", at.Left(ArrowWidth), "", () => _page[key] = page - 1, icon: OldIcons.Left);
        B.Word(id + " page", at.Inset(ArrowWidth + 10, 0), $"{page + 1} of {pages}", 30, OldWatchUi.Align.Middle, shrink: 20);
        if (page < pages - 1) B.Key(id + " next", at.End(ArrowWidth), "", () => _page[key] = page + 1, icon: OldIcons.Right);
        return page;
    }

    private void EventKeys(Box row, OldChallengesEvent now)
    {
        var keys = new List<(string Name, Action Press, int Color)>();
        var over = now.Phase == OldChallengesPhase.Collecting;
        if (now.Info.Count > 0 || now.More.Length > 0) keys.Add(("Event Info", () => Enter("event:info"), OldPaint.Go));
        if (!over && now.Keepsakes.Length > 0) keys.Add(("Rooms", () => Enter("event:rooms"), OldPaint.Go));
        if (!over && now.Items.Count > 0) keys.Add(("Bonus Items", () => Enter("event:items"), OldPaint.Go));
        if (!over && now.Boost is not null) keys.Add(("XP Boost", () => Enter("event:boost"), OldPaint.Go));
        if (now.Shop.Id.Length > 0) keys.Add(("Spend Credits", () => OldMenus.Open("room", now.Shop.Id), OldPaint.Go));
        for (var i = 0; i < keys.Count; i++) B.Key("event " + keys[i].Name, row.Part(i, Math.Max(keys.Count, 3)), keys[i].Name, keys[i].Press, keys[i].Color, keys.Count > 4 ? 28 : 32);
    }

    private void EventPart(Box all)
    {
        if (_data.Event is not { } now)
        {
            Title("Challenges");
            if (_data.EventKnown) Middle(all, NoEvent);
            else Waiting(all, "event", "Looking for an event…");
            return;
        }
        switch (View)
        {
            case "event:rooms" or "event:bonus": EventRooms(all, now); break;
            case "event:items": Items(all, now); break;
            case "event:boost": Boost(all, now); break;
            case "event:more": Title(now.Name); B.Word("more", all.Inset(40, 20), now.More, 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22); break;
            default: Info(all, now); break;
        }
    }

    private void Info(Box all, OldChallengesEvent now)
    {
        Title("Event Info");
        var body = all;
        if (now.Beta)
        {
            B.Word("beta", all.Foot(70), "This is a limited-time beta feature. Players who are not eligible for this feature now will be given access in the future.", 26, OldWatchUi.Align.Middle, wrap: true, shrink: 20);
            body = all.Above(70, 12);
        }
        var top = body.Top(now.Picture is null ? 210 : 290);
        var words = top;
        if (now.Picture is not null)
        {
            Image("picture", top.Left(515), now.Picture);
            words = top.RightOf(515, 34);
        }
        B.Word("name", words.Top(64), now.Name, 48, shrink: 28);
        B.Word("bonus", words.Below(64, 4).Top(now.Picture is null ? 60 : 130), now.Daily is { } daily ? $"Bonus: earn {Times(daily.Times)} more XP during your first {daily.Minutes} minutes in public rooms each day." : "Play public rooms as usual to earn XP.", 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
        if (now.More.Length > 0) B.Key("more info", words.Foot(66).Left(260), "More Info", () => Enter("event:more"), OldPaint.Go, 32);

        var panels = body.Below(top.H, 28);
        if (now.Picture is null) panels = panels.Top(320);
        var count = Math.Min(now.Info.Count, 3);
        for (var i = 0; i < count; i++)
        {
            var at = panels.Part(i, count, 20);
            B.Panel("panel " + i, at);
            B.Word("panel title " + i, at.Inset(24, 18).Top(56), now.Info[i].Title, 34, OldWatchUi.Align.Top, wrap: true, shrink: 24, color: OldPaint.Heading);
            B.Word("panel text " + i, at.Inset(24, 18).Below(56, 8), now.Info[i].Text, 32, OldWatchUi.Align.Top, wrap: true, shrink: 20);
        }
        if (count == 0) Middle(panels, "Nothing more to know about this event yet.");
    }

    // ── Where the event is ──

    private void EventRooms(Box all, OldChallengesEvent now)
    {
        Title("Event Rooms");
        var bonus = View == "event:bonus";
        var body = all;
        if (now.Rooms?.Any(r => r.Bonus) == true || bonus)
        {
            InnerTabs(all.Top(TabHeight), ("Event Rooms", "event:rooms"), ("Bonus Rooms", "event:bonus"));
            body = all.Below(TabHeight, 24);
        }
        if (now.Keepsakes.Length == 0) { Middle(body, "This event has no rooms of its own. Play public rooms as usual to earn XP."); return; }
        if (now.Rooms is not { } rooms) { Waiting(body, "event", "Loading rooms…"); return; }

        var lists = rooms.Where(r => r.Bonus == bonus).ToList();
        if (lists.Count == 0) { Middle(body, bonus ? "This event has no bonus rooms." : "No event rooms yet. Check back soon!"); return; }

        var list = lists[Math.Clamp(_page.GetValueOrDefault("list" + bonus), 0, lists.Count - 1)];
        ListPicker(body.Top(ToolHeight), lists, list, bonus);
        var head = body.Below(ToolHeight, 12).Top(44);
        B.Word("rooms say", head.LeftOf(430, 20), bonus ? now.BonusText : now.RoomsText, 30, shrink: 20);
        if (list.NextRoomIn > 0) B.Word("next room", head.End(430), $"New room in {Time(list.NextRoomIn)}", 30, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);

        var grid = body.Below(ToolHeight + 56, 14);
        if (list.Today is { } today)
        {
            var side = grid.Left(560);
            B.Word("today", side.Top(44), today.Note.Length > 0 ? today.Note : bonus ? "Today's Bonus Room" : "Today's Room", 34, OldWatchUi.Align.Middle, shrink: 24, color: OldPaint.Heading);
            var card = side.Below(44, 12);
            var tall = Math.Min(560 * 9f / 16, card.H - 88);
            RoomCard("today room", card.Top(tall + 88), today.Picture, today.Name, Found(today, now), () => OldMenus.Open("room", today.Id));
            grid = grid.RightOf(560, 36);
        }

        if (list.Item is { } item)
        {
            Middle(grid with { H = grid.H * 0.6f }, $"{(item.Name.Length > 0 ? item.Name : "A bonus item")} unlocks these {list.Rooms.Count} rooms.");
            var key = grid.Top(84) with { Y = grid.Y + grid.H * 0.62f };
            ItemKey("unlock", key.Inset((key.W - 420) / 2, 0), item, 34);
            return;
        }
        var columns = list.Today is null ? 4 : 2;
        var perPage = columns * 2;
        var foot = grid.Foot(ToolHeight);
        var many = list.Rooms.Count > perPage;
        if (list.Rooms.Count == 0) { Middle(grid, "No rooms here yet. Check back soon!"); return; }
        var page = many ? Pages("rooms " + list.Name, foot, list.Rooms.Count, perPage) : 0;
        if (many) grid = grid.Above(ToolHeight, 14);
        for (var i = 0; i < perPage && page * perPage + i < list.Rooms.Count; i++)
        {
            var room = list.Rooms[page * perPage + i];
            RoomCard("room " + room.Id, grid.Cell(i, columns, 2, 24), room.Picture, room.Name, Found(room, now), () => OldMenus.Open("room", room.Id));
        }
    }

    private static string Found(OldChallengesRoom room, OldChallengesEvent now) =>
        room.Hidden == 0 ? "" : room.Found >= room.Hidden ? $"All {room.Hidden} {now.Keepsakes} found" : $"{room.Found} of {room.Hidden} {now.Keepsakes} found";

    private void ListPicker(Box row, List<OldChallengesRooms> lists, OldChallengesRooms list, bool bonus)
    {
        if (lists.Count == 1) { B.Word("list", row, list.Name, 32, OldWatchUi.Align.Middle, shrink: 22); return; }
        var i = lists.IndexOf(list);
        void To(int next) => _page["list" + bonus] = (next + lists.Count) % lists.Count;
        B.Key("list back", row.Left(ArrowWidth), "", () => To(i - 1), icon: OldIcons.Left);
        B.Word("list", row.Inset(ArrowWidth + 14, 0), $"{list.Name} ({i + 1} of {lists.Count})", 32, OldWatchUi.Align.Middle, shrink: 20);
        B.Key("list next", row.End(ArrowWidth), "", () => To(i + 1), icon: OldIcons.Right);
    }

    private void ItemKey(string id, Box at, OldChallengesItem item, float size)
    {
        if (item.Owned) B.Word(id + " owned", at, "Owned", size, OldWatchUi.Align.Middle, color: OldPaint.Heading);
        else if (item.RoomId.Length > 0) B.Key(id, at, "Go To Room", () => OldMenus.Open("room", item.RoomId), OldPaint.Go, size);
        else B.Key(id, at, $"Buy: {item.Price:N0}", () => OldMenus.Open("store", "item:" + item.Id), OldPaint.Go, size, icon: OldIcons.Token);
    }

    private void Items(Box all, OldChallengesEvent now)
    {
        Title("Bonus Items");
        if (now.Items.Count == 0) { Middle(all, "This event has no bonus items."); return; }
        var bonus = now.Rooms?.Where(r => r.Bonus).ToList();
        var head = all.Top(50);
        B.Word("items say", head.LeftOf(420, 20), $"These help you find extra {(now.Keepsakes.Length > 0 ? now.Keepsakes : "XP")} in Bonus Rooms.", 30, shrink: 20);
        if (bonus is { Count: > 0 }) B.Word("lists", head.End(420), $"{bonus.Count(r => r.Item is null)}/{bonus.Count} room lists unlocked!", 30, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);

        const int rows = 4;
        var many = now.Items.Count > rows;
        var list = all.Below(50, 12);
        var page = many ? Pages("items", all.Foot(ToolHeight), now.Items.Count, rows) : 0;
        if (many) list = list.Above(ToolHeight, 16);
        for (var i = 0; i < rows && page * rows + i < now.Items.Count; i++)
        {
            var item = now.Items[page * rows + i];
            var row = list.Row(i, rows, 16);
            B.Panel("item " + item.Id, row);
            Image("picture " + item.Id, row.Inset(12, 8).Left(row.H - 16), item.Picture);
            var words = row.LeftOf(340, 20).RightOf(row.H, 20);
            B.Word("name " + item.Id, words.Top(row.H * 0.56f), item.Name, 36, shrink: 22);
            B.Word("detail " + item.Id, words.Foot(row.H * 0.44f).Top(34), item.Owned ? "You have this item" : item.RoomId.Length > 0 ? $"Visit ^{item.RoomName} to unlock this item!" : "From the Store", 26, shrink: 20);
            ItemKey("get " + item.Id, row.End(320).Inset(16, (row.H - 74) / 2), item, 32);
        }
    }

    private void Boost(Box all, OldChallengesEvent now)
    {
        Title("XP Boost");
        if (now.Boost is not { } boost) { Middle(all, "This event has no XP boost."); return; }
        var plate = all.Inset(130, 20);
        B.Panel("boost", plate);
        var inside = plate.Inset(50, 34);
        var what = $"Gain {Times(boost.Times)} the XP you've earned in the past {boost.Past}, up to {boost.UpTo:N0} XP.";
        var (big, small) = boost.State switch
        {
            OldChallengesBoostState.Coming => ("Waiting for your XP boost to arrive…", "This takes a moment. You can close the menu."),
            OldChallengesBoostState.Resting => ("XP has been boosted!", $"Available again in {Time(boost.ReadyIn)}"),
            _ => (boost.Xp > 0 ? $"Boost now to earn {boost.Xp:N0} XP" : "Play first, then boost", boost.Xp > 0 ? what : "You must earn some XP before you can boost it."),
        };
        B.Word("boost big", inside.Top(120), big, 54, OldWatchUi.Align.Middle, wrap: true, shrink: 34);
        B.Word("boost small", inside.Below(120, 10).Top(110), small, 34, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        B.Word("boost once", inside.Below(240, 14).Top(100), $"This boost can only be used once every {boost.Every}. Use it wisely to get ahead using extra XP.", 28, OldWatchUi.Align.Middle, wrap: true, shrink: 22);
        if (boost.State != OldChallengesBoostState.Ready) return;

        var cheaper = boost.Price < boost.FullPrice;
        var keys = inside.Foot(96);
        B.Key("buy", keys.Inset((keys.W - 480) / 2, 0), _busy == "boost" ? "Boosting…" : $"Boost Now: {boost.Price:N0}",
            () => Confirm($"Boost your XP by {boost.Xp:N0} for {boost.Price:N0} tokens?", "Boost Now", () => Do("boost", _data.BuyBoost, "Boost bought! Your XP is on its way.")),
            OldPaint.Main, 38, icon: OldIcons.Token, usable: boost.Xp > 0 && _busy.Length == 0);
        var note = inside.Above(96, 20).Foot(66);
        if (boost.Plus) B.Word("plus", note, cheaper ? $"Your RR+ price. Without RR+: {boost.FullPrice:N0}" : "", 28, OldWatchUi.Align.Middle, color: OldPaint.Heading);
        else B.Key("get plus", note.Inset((note.W - 480) / 2, 0), "Get a discount with RR+", () => OldMenus.Open("store", "plus"), OldPaint.Go, 30);
    }

    // ── One of several rewards ──

    private void Pick(Box all)
    {
        Title("Choose your Reward!");
        if (_data.Pick is not { } pick)
        {
            if (_chose) Middle(all, "Reward chosen!\nIt's with your other things now.");
            else if (_data.PickKnown) Middle(all, "There's no reward to choose right now.\nCome back when you've earned one.");
            else Waiting(all, "reward", "Loading your rewards…");
            return;
        }
        if (View == "reward:double")
        {
            Middle(all.Above(60), pick.DoubleText);
            B.Word("rule", all.Foot(50), $"Go back to choose. We'll pick for you in {Time(pick.SecondsLeft)}.", 28, OldWatchUi.Align.Middle, shrink: 20);
            return;
        }
        var head = all.Top(100);
        B.Word("reason", head.Top(52), pick.Reason, 40, OldWatchUi.Align.Middle, shrink: 26);
        B.Word("rule", head.Foot(42), $"Pick one! We'll pick for you in {Time(pick.SecondsLeft)}, or when you leave this page.", 28, OldWatchUi.Align.Middle, shrink: 20);

        var cards = all.Below(100, 18);
        if (pick.Double.Length > 0)
        {
            var row = cards.Foot(66);
            B.Word("double", row.LeftOf(240, 24), pick.Double, 30, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);
            if (pick.DoubleText.Length > 0) B.Key("double more", row.End(240), "More Info", () => Enter("reward:double"), OldPaint.Go, 30);
            cards = cards.Above(66, 18);
        }
        var count = Math.Min(pick.Choices.Count, 3);
        if (count == 0) { Middle(cards, "These rewards didn't load. Go back and one is picked for you."); return; }
        for (var i = 0; i < count; i++)
        {
            var choice = pick.Choices[i];
            var index = i;
            var at = cards.Part(i, 3, 30) with { };
            at = at with { X = at.X + (3 - count) * (at.W + 30) / 2 };
            B.Panel("card " + i, at);
            var inside = at.Inset(24, 20);
            var side = Math.Min(inside.W, inside.H - 80 - 16 - 116 - 12);
            var spare = (inside.H - side - 12 - 116 - 16 - 80) / 2;
            var words = inside.Below(side + spare, 12).Top(116);
            Image("picture " + i, new(inside.X + (inside.W - side) / 2, inside.Y + spare / 2, side, side), choice.Picture);
            B.Word("name " + i, words.Top(72), choice.Name, 32, OldWatchUi.Align.Middle, wrap: true, shrink: 22);
            B.Word("value " + i, words.Foot(40), Worth(choice), 26, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
            var id = "get " + i;
            B.Key(id, inside.Foot(80), _busy == id ? "Getting…" : "Get Item", () => Do(id, done => _data.Take(index, problem => { _chose = problem is null; done(problem); }), ""), OldPaint.Main, usable: _busy.Length == 0);
        }
    }

    private static string Worth(OldChallengesChoice choice)
    {
        var stars = choice.Stars > 0 ? $"{choice.Stars} {(choice.Stars == 1 ? "star" : "stars")}" : "";
        return choice.Value <= 0 ? stars : stars.Length > 0 ? $"{stars}, value {choice.Value:N0}" : $"Value {choice.Value:N0}";
    }

    // ── Bringing friends ──

    private static void Invite() => OldMenus.Open("people", "invite");

    private void Referral(Box all)
    {
        Title("Referral Rewards");
        if (View == "referral:promotion")
        {
            B.Word("promotion", all.Inset(40, 20).Above(84), _data.Promotion.Text, 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
            B.Key("invite", all.Foot(84).End(420), "Invite Friends", Invite, OldPaint.Main);
            return;
        }
        if (View == "referral:verify")
        {
            var email = _data.Referrals?.MustVerify == OldChallengesVerify.Email;
            Middle(all with { H = all.H * 0.55f }, $"Add {(email ? "an email" : "a phone number")} to your account first, then come back to claim your reward.");
            var key = all.Inset((all.W - 460) / 2, 0) with { Y = all.Y + all.H * 0.6f, H = 90 };
            B.Key("verify", key, email ? "Add Email" : "Add Phone Number", () => OldMenus.Open("me", email ? "email" : "phone"), OldPaint.Main);
            return;
        }
        InnerTabs(all.Top(TabTall), ("Reward Progress", "referral"), ("Referred Friends", "referral:friends"));
        var body = all.Below(TabTall, 26);
        if (View == "referral") Progress(body);
        else Friends(body);
    }

    private void Progress(Box all)
    {
        if (_data.Referrals is not { } mine) { Waiting(all, "referral", "Loading your rewards…"); return; }
        if (_data.Promotion is { Name.Length: > 0 } promotion)
        {
            var row = all.Top(66);
            B.Word("promotion", row.LeftOf(260, 24), promotion.Name, 32, shrink: 22, color: OldPaint.Heading);
            B.Key("details", row.End(260), "Full Details", () => Enter("referral:promotion"), OldPaint.Go, 30);
            all = all.Below(66, 14);
        }
        var none = mine.Verified == 0;
        B.Word("thanks", all.Top(80), none
            ? "It's more fun in Rec Room with friends! Earn rewards for every friend that joins Rec Room and verifies their account!"
            : "Thanks for being part of Referral Rewards. Here's your progress:", 30, wrap: true, shrink: 22);
        var foot = all.Foot(ToolHeight);
        var list = all.Below(80, 12);
        var column = list.End(260);
        var many = mine.Rewards.Count > Rows;
        var bars = (many ? list.Above(ToolHeight, 16) : list).LeftOf(260, 24);
        B.Panel("counts", column.Above(110, 20));
        var counts = column.Above(110, 20).Inset(14, 18);
        Count("verified", counts.Row(0, 2, 10), mine.Verified, "Verified Referrals");
        Count("claimed", counts.Row(1, 2, 10), mine.Claimed, "Rewards Claimed");
        B.Key("invite", column.Foot(110), "Invite Friends", Invite, none ? OldPaint.Main : OldPaint.Go, 32);
        if (mine.Rewards.Count == 0) { Middle(bars, "There are no referral rewards right now."); return; }
        RewardRows(bars, foot.LeftOf(260, 24), mine.Rewards, "friends", "referral", "Reward claimed! Choose it on the page that opens next.", (reward, done) => _data.ClaimReferral(reward.Index, done),
            mine.MustVerify != OldChallengesVerify.Nothing ? () => Enter("referral:verify") : null);
    }

    private void Count(string id, Box at, int count, string name)
    {
        B.Word(id, at.Top(at.H * 0.6f), count.ToString("N0"), 72, OldWatchUi.Align.Middle, shrink: 36);
        B.Word(id + " name", at.Foot(at.H * 0.36f), name, 26, OldWatchUi.Align.Middle, wrap: true, shrink: 20);
    }

    private void Friends(Box all)
    {
        const int rows = 5;
        var top = all.Top(RowHeight);
        _searched = B.Field("search", top.LeftOf(320), "Search for a friend").Trim();
        var list = all.Below(RowHeight, 24);
        var friends = _data.Friends(_searched);
        B.Key("invite", top.End(320), "Invite Friends", Invite, friends is { Count: 0 } && _searched.Length == 0 ? OldPaint.Main : OldPaint.Go, 32);
        if (friends is null) { Waiting(list, "friends", "Loading your friends…"); return; }
        if (friends.Count == 0)
        {
            Middle(list, _searched.Length > 0 ? $"Nada! Looks like nothing matches \"{(_searched.Length > 40 ? _searched[..40] + "…" : _searched)}\"." : "It's more fun with friends!\nInvite friends to join Rec Room.");
            return;
        }
        var page = Pages("friends " + _searched, list.Foot(ToolHeight), friends.Count, rows);
        list = list.Above(ToolHeight, 16);
        for (var i = 0; i < rows && page * rows + i < friends.Count; i++)
        {
            var friend = friends[page * rows + i];
            var row = list.Row(i, rows, 16);
            PersonRow("friend " + friend.AccountId, row, friend.Picture, friend.Name, "@" + friend.Username, () => OldMenus.Open("profile", friend.AccountId), 420);
            var yes = friend.VerifiedOn.Length > 0;
            B.Word("verified " + friend.AccountId, row.End(400), yes ? $"Verified {friend.VerifiedOn}" : "Not verified yet", 28, OldWatchUi.Align.Right, shrink: 20, color: yes ? OldPaint.Heading : OldPaint.White);
        }
    }
}

// The challenges menu in the game: the new player's list, a choice of rewards
// and what friends bring. The limited-time event is in OldChallengesGameEvent.cs.
//
// The new player's list, the choice and the friends come from the models the
// game's own pages are made of; the rewards for friends from what it asks the
// server with.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed partial class OldChallengesGame : IOldChallengesData
{
    private const string Trouble = "That didn't work. Try again in a moment.", NoLoad = "That didn't load. Try again in a moment.";
    private const string Playing = "You can't claim rewards during a game. Come back when it's over.";
    private const string Accounts = "OPMAPIOEIFG", Tasks = "Challenges", Choice = "Reward", Brought = "Friends";
    private const float Patience = 12;

    /// <summary>The choice the game asked for last, until a menu takes it.</summary>
    private static object? _handed;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly OldChallengesDrawings _drawings;
    private readonly Dictionary<string, string> _problems = new();
    private readonly Dictionary<string, object> _services = new();
    private readonly HashSet<string> _told = new();

    private OldChallengesGame(OldWatchUi ui) => (_ui, _models, _drawings) = (ui, new(ui, _ => { }), new(ui));

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register()
    {
        OldMenusInGame.Add("challenges", ui => new OldChallengesMenu(new OldChallengesGame(ui)));
        OldMenusInGame.Lead("ShowScreenAndGoToRewardSelection", "challenges", a => Waiting(a[0]));
    }

    /// <summary>For ShowScreenAndGoToRewardSelection: keeps the choice, which
    /// can't be found again from outside, and tells what to open the menu with.</summary>
    public static string Waiting(object? choice)
    {
        _handed = choice;
        // It comes at the end of a game, when the watch is closed.
        Plex.Later(() => OldGame.Or("challenges: opening the watch", false, () =>
        {
            if (OldGame.Static("RecRoom.Core.WatchUI", "get_Local") is { } watch) OldGame.Call(watch, "AuthorityOpenMenuDetached", false);
            return true;
        }));
        return "reward";
    }

    private float Now => Plex.Now(_ui);

    // ── What went wrong ──

    public string? Problem(string what) => _problems.GetValueOrDefault(what);

    public void Reload(string what)
    {
        _problems.Remove(what);
        switch (what)
        {
            case "new-player": _models.Forget(Tasks); _tasks = new(2); break;
            case "event": ForgetEvent(); break;
            case "reward": _models.Forget(Choice); (_pick, _choices) = (null, null); break;
            case "referral": (_asked, _referrals) = (null, null); break;
            case "friends": _models.Forget(Brought); _friends = new(2); break;
        }
    }

    /// <summary>A part that can't be read says so on its page, and is tried again.</summary>
    private T? Read<T>(string what, Func<T?> read) where T : class
    {
        var fine = false;
        var value = OldGame.Or<T?>("challenges: " + what, null, () =>
        {
            var it = read();
            fine = true;
            return it;
        });
        if (!fine) _problems.TryAdd(what, NoLoad);
        else if (value is not null) _problems.Remove(what);
        return value;
    }

    private void Tell(string what, string text)
    {
        if (_told.Add(what)) Mod.Log.Msg("[menus] challenges: " + text);
    }

    /// <summary>The game keeps its services in a container, by their interface.</summary>
    private object Service(string type)
    {
        if (_services.TryGetValue(type, out var known)) return known;
        return _services[type] = OldGame.Service(type);
    }

    /// <summary>For a method that hands its result back in its last value.</summary>
    private static object? Handed(object target, string method, object given)
    {
        var values = new[] { given, null };
        var it = target.GetType().GetMethods().First(m => m.Name == method && m.GetParameters().Length == 2);
        return it.Invoke(target, values) is true ? values[1] : null;
    }

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number));

    /// <summary>A time that may be missing. It comes as a box around the time
    /// itself, which only the game can look into.</summary>
    private static DateTime? Maybe(object? time)
    {
        return time is null ? null : Unboxed(Game.Pointer(time));

        static DateTime? Unboxed(IntPtr box)
        {
            if (box == IntPtr.Zero) return null;
            var type = IL2CPP.il2cpp_object_get_class(box);
            if (Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(type)) == "DateTime")
                // The upper two bits say which clock it is by.
                return new DateTime(Marshal.ReadInt64(IL2CPP.il2cpp_object_unbox(box)) & 0x3FFFFFFFFFFFFFFF, DateTimeKind.Utc).ToLocalTime();
            return OldGame.Unboxed(Inside("has_value")) is true ? Unboxed(Inside("value")) : null;

            IntPtr Inside(string name)
            {
                var field = IL2CPP.il2cpp_class_get_field_from_name(type, name);
                return field != IntPtr.Zero ? IL2CPP.il2cpp_field_get_value_object(field, box) : throw new MissingFieldException($"a time has no {name}");
            }
        }
    }

    private void Answer(object? promise, Action<string?> done, Action<OldAnswer>? fine = null)
    {
        if (promise is null) { done(Trouble); return; }
        OldWaiting.Then(_ui, new OldAnswer(promise), answer =>
        {
            if (answer is null || answer.Failed) { done(answer?.Problem is { Length: > 0 } why ? why : Trouble); return; }
            if (fine is null) done(null);
            else fine(answer);
        });
    }

    private void Try(string what, Action<string?> done, Action act)
    {
        if (!OldGame.Or("challenges: " + what, false, () => { act(); return true; })) done(Trouble);
    }

    // ── New player ──

    private OldReading<IReadOnlyList<OldChallengesTask>> _tasks = new(2);
    private readonly OldReading<object> _isNew = new(2);

    public bool HasNewPlayer => _isNew.Get(Now, () => OldGame.Or("challenges: being new", false, () => OldGame.Call(Service("MMJHCJFIMHH"), "MCKABPHFFDF") is true)) is true;

    public IReadOnlyList<OldChallengesTask>? NewPlayer => _tasks.Get(Now, () => Read("new-player", ReadTasks));

    private OldModel Challenges() => _models.Need(Tasks, "RRUI.Data.ChallengeListModel", it => OldGame.Call(it, "Set", false));

    private IReadOnlyList<OldChallengesTask>? ReadTasks()
    {
        var model = Challenges();
        if (model.Shown() is not { } shown)
        {
            if (model.Failed) _problems.TryAdd("new-player", NoLoad);
            return null;
        }
        var tasks = shown.Select(Task).ToList();
        Tell("new-player", $"{tasks.Count} for a new player after {model.Age:0.0} s");
        return tasks;
    }

    private OldChallengesTask Task(object it)
    {
        var id = Whole(OldGame.Call(it, "KDJPCPNGCJD"));
        var set = OldGame.Call(it, "PBPJFPJAEHK");
        var parts = OldGame.Items(set).ToList();
        var part = parts.FindIndex(p => Whole(OldGame.Call(p, "KDJPCPNGCJD")) == id);
        var last = part == parts.Count - 1;
        return new(id, set is null ? "" : OldGame.Call(set, "PBPGPHMFGHP") as string ?? "", Text(it), part + 1, Math.Max(1, parts.Count), Done(it), OldGame.Call(it, "OBHDMGAGMMJ") is true)
        {
            Help = OldGame.Call(it, "NLENENPIOMC") as string ?? "",
            Tip = Picture($"tip {id}", OldGame.Call(it, "BNEKANMPMAA")),
            Reward = Picture($"reward {id}", OldGame.Call(it, "JAJCAKKICIB")),
            // The last part of a set is what earns the set's own reward.
            SetReward = last || set is null ? null : Picture($"set of {id}", OldGame.Call(set, "JAJCAKKICIB")),
            Steps = parts.Select(p => (Text(p), Done(p))).ToList(),
        };

        static string Text(object task) => OldGame.Call(task, "MNALFFFBMOP") as string ?? "";
        static bool Done(object task) => OldGame.Call(task, "OBICIJPMINP") is true;
        string? Picture(string name, object? picture) => _ui.Alive(picture) ? _drawings.Name(name, picture) : null;
    }

    public void Skip(int task, Action<string?> done) => Try("skipping", done, () =>
    {
        if (Challenges().Shown()?.FirstOrDefault(t => Whole(OldGame.Call(t, "KDJPCPNGCJD")) == task) is not { } it) { done("This challenge is done already."); return; }
        Answer(OldGame.Call(it, "NOOEIANEKDJ"), problem =>
        {
            if (problem is null) Reload("new-player");
            done(problem);
        });
    });

    // ── The old page for daily and weekly ones ──

    public void OpenDaily() => OpenOld("ShowDailySubscreen");
    public void OpenWeekly() => OpenOld("ShowWeeklySubscreen");

    private void OpenOld(string tab) => OldGame.Or("challenges: the daily page", false, () =>
    {
        if (_ui.AnyWatch() is not { } watch) return false;
        var old = OldMenusInGame.Flow(watch, "AGUI.StackedUI.ChecklistWatchUIFlow");
        // When it is what opened this menu, it is right below.
        if (OldGame.Call(watch, "IsFlowOnStack", old) is true) OldGame.Call(watch, "PopFlow");
        else OldGame.Call(watch, "PushFlow", old, null);
        OldGame.Call(old, tab);
        return true;
    });

    // ── One of several rewards ──

    private object? _reward;
    private List<(object Way, OldChallengesChoice Shown)>? _choices;
    private OldChallengesPick? _pick;
    private DateTime? _until;
    private (Action<string?> Done, float Until)? _taking;

    /// <summary>Takes over a new choice, and hears whether one was made.</summary>
    private object? Reward()
    {
        if (_handed is { } given)
        {
            _models.Forget(Choice);
            (_reward, _handed, _pick, _choices, _taking) = (given, null, null, null, null);
        }
        if (_taking is { } taking && (Chosen || Now > taking.Until))
        {
            _taking = null;
            taking.Done(Chosen ? null : Trouble);
        }
        return _reward;
    }

    private bool Chosen => _reward is { } reward && OldGame.Or("challenges: the choice", false, () => OldGame.Get(reward, "CHKBOFEDFHF") is true);

    public bool PickKnown => Reward() is null || Chosen;

    public OldChallengesPick? Pick
    {
        get
        {
            if (PickKnown) return null;
            _pick ??= Read("reward", ReadPick);
            return _pick is null ? null : _pick with { SecondsLeft = Left(_until) };
        }
    }

    /// <summary>The game goes by the server's clock, which may not be this computer's.</summary>
    private static DateTime Clock => OldGame.Or("challenges: the server's clock", null, () => OldGame.Time(OldGame.Static("RecNet.Matchmaking", "GEDFIMIAIJN"))) ?? DateTime.Now;

    private static double Left(DateTime? until) => until is { } end ? Math.Max(0, (end - Clock).TotalSeconds) : 0;

    private OldChallengesPick? ReadPick()
    {
        var model = _models.Need(Choice, "RRUI.Data.RewardSelectionModel", it => OldGame.Call(it, "Set", _reward));
        if (model.Get("RewardSelection") is not { } selection)
        {
            if (model.Late) _problems.TryAdd("reward", NoLoad);
            return null;
        }
        _until = OldGame.Time(OldGame.Get(_reward!, "NPKCBIJGIDC"));
        var twice = "";
        var seen = new HashSet<int>();
        _choices = new();
        foreach (var way in OldGame.Items(OldGame.Call(model.It, "GetItemModelData")))
        {
            // A choice that has nothing in it repeats the first one.
            if (OldGame.Get(way, "PPOOMFBLJKG") is not { } drop || !seen.Add(Whole(OldGame.Call(drop, "BDNPIOOBFNP")))) continue;
            _choices.Add((way, Shown(drop)));
            // The last one is better with RR+: what it is then, and what without.
            if (OldGame.Get(way, "INMIDEGLHBA") is { } plus)
                twice = !WatchUi.Same(plus, drop) ? $"With RR+ you'd get \"{Name(plus)}\" instead of \"{Name(drop)}\"" : $"\"{Name(drop)}\" is your RR+ reward";
        }
        Tell("reward", $"{_choices.Count} rewards to choose from after {model.Age:0.0} s, {Left(_until):0} s left");
        return new(OldGame.Call(selection, "ABGLLJPIMIO") is string { Length: > 0 } reason ? reason : "You earned a reward!", 0, _choices.Select(c => c.Shown).ToList(), twice);
    }

    private static string Name(object drop) => OldGame.Call(drop, "PAOFGLNLIOD") as string ?? "";

    private OldChallengesChoice Shown(object drop)
    {
        var rarity = Whole(OldGame.Call(drop, "HLACMCFEFOH")); // 0, 10, 20… and -1 for none
        return new(Name(drop), _drawings.Name($"drop {OldGame.Call(drop, "BDNPIOOBFNP")}", drop), rarity < 0 ? 0 : rarity / 10 + 1, OldGame.Or("challenges: what a reward is worth", 0, () => Whole(OldGame.Call(drop, "JEKOOJODKBP"))));
    }

    public void Take(int choice, Action<string?> done) => Try("choosing", done, () =>
    {
        if (_choices is not { } choices || choice >= choices.Count || PickKnown) { done("This reward was chosen already."); return; }
        if (OldGame.Get(choices[choice].Way, "MJIEGPFKHCF") is not { } act) { done(Trouble); return; }
        _taking = (done, Now + Patience);
        OldGame.Call(act, "Invoke");
        Reward();
    });

    public void TakeAny()
    {
        if (_taking is not null || PickKnown) return;
        OldGame.Or("challenges: choosing for you", false, () =>
        {
            if (_models.Known(Choice) is { } model) OldGame.Call(model.It, "AutoSelectReward");
            return true;
        });
    }

    // ── Bringing friends ──

    private OldAnswer? _asked;
    private float _askedAt;
    private OldChallengesReferrals? _referrals;
    private OldReading<IReadOnlyList<OldChallengesFriend>> _friends = new(2);

    public (string Name, string Text) Promotion => ("", "");

    public OldChallengesReferrals? Referrals => _referrals ??= _problems.ContainsKey("referral") ? null : Read("referral", ReadReferrals);

    private OldChallengesReferrals? ReadReferrals()
    {
        if (_asked is null) (_asked, _askedAt) = (new OldAnswer(OldGame.Static("LINKIECPDML", "OIGCJBBHCHA")!), Now);
        if (!_asked.Done && Now < _askedAt + Patience) return null;
        if (_asked.As(OldGame.Type("PAJCMPNMKCL")) is not { } it)
        {
            _problems["referral"] = _asked.Problem is { Length: > 0 } why ? why : NoLoad;
            return null;
        }
        var verified = Whole(OldGame.Call(it, "MFMPCAHJIBL"));
        var rewards = OldGame.Items(OldGame.Call(it, "GFKDFPGFKNP")).Select(r =>
        {
            var tier = OldGame.Call(r, "OEBNBNMEJLF")!;
            var choices = Whole(OldGame.Call(tier, "KKGICFKIGLL"));
            return new OldChallengesReward(Whole(OldGame.Call(tier, "BLNNHBLAOAM")), choices > 1 ? $"Choose one of {choices} rewards" : "Reward", null,
                verified, Whole(OldGame.Call(tier, "BCOEANKLMCH")), (OldChallengesClaim)Whole(OldGame.Call(r, "OMKACDDIFKH")));
        }).OrderBy(r => r.Need).ToList();
        Tell("referral", $"{rewards.Count} rewards for bringing friends after {Now - _askedAt:0.0} s");
        return new(verified, rewards.Count(r => r.State == OldChallengesClaim.Claimed), rewards, MustVerify());
    }

    /// <summary>The game asks for a way to reach the player before it gives
    /// anything: a phone number, or for a junior a parent's email.</summary>
    private static OldChallengesVerify MustVerify() => OldGame.Or("challenges: the account", OldChallengesVerify.Nothing, () =>
    {
        if (OldGame.Static(Accounts, "ODGLAFHKFDL") is not { } me) return OldChallengesVerify.Nothing;
        if (OldGame.Plain(OldGame.Call(me, "LPKMIECBPGC")) is true) return OldGame.Call(me, "BCJGOKKICJM") is true ? OldChallengesVerify.Nothing : OldChallengesVerify.Email;
        return OldGame.Plain(OldGame.Call(me, "OHCCCPOFLKC")) is string { Length: > 0 } ? OldChallengesVerify.Nothing : OldChallengesVerify.Phone;
    });

    public void ClaimReferral(int reward, Action<string?> done) => Try("claiming for friends", done, () =>
    {
        if (!OldGame.Or("challenges: room for a gift", true, () => OldGame.Static("GameManager", "get_Instance") is not { } games || OldGame.Get(games, "CanSpawnGiftPackageInCurrentState") is not false)) { done(Playing); return; }
        Answer(OldGame.Static("LINKIECPDML", "OIIDPOAJNIL", reward), done, answer =>
        {
            var got = OldGame.Items(answer.As(OldGame.ListOf(OldGame.Type("AFEFBIKADAP+GLOFCEJBIGB")))).Any();
            Reload("referral");
            done(got ? null : "This reward can't be claimed now. Try again later.");
        });
    });

    public IReadOnlyList<OldChallengesFriend>? Friends(string search)
    {
        var all = _friends.Get(Now, () => Read("friends", ReadFriends));
        return search.Length == 0 ? all : all?.Where(f => f.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || f.Username.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private IReadOnlyList<OldChallengesFriend>? ReadFriends()
    {
        var model = _models.Need(Brought, "RRUI.Data.PlayerReferralListModel", _ => { });
        if (model.Shown() is not { } shown)
        {
            if (model.Failed) _problems.TryAdd("friends", NoLoad);
            return null;
        }
        Tell("friends", $"{shown.Count} friends brought after {model.Age:0.0} s");
        return shown.Select(f =>
        {
            var id = Whole(OldGame.Call(f, "PCNAOHJLCPK"));
            var player = OldPlayers.Find(id, out var loading);
            var on = Maybe(OldGame.Call(f, "KIDEDGHHOLE"));
            return new OldChallengesFriend($"{id}", player?.Name ?? (loading ? "…" : "Unknown player"), player?.Username ?? "…", player?.Picture, on?.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }).ToList();
    }

    // ── Pictures and leaving ──

    public void Paint(object place, string picture) => _drawings.Paint(place, picture);

    public void Close()
    {
        _models.Drop();
        _drawings.Clear();
        _services.Clear();
        _problems.Clear();
        (_pick, _choices, _taking) = (null, null, null);
        // What was read stays, so the page isn't empty when it's back on show.
        _tasks.Again();
        _friends.Again();
        _isNew.Again();
        (_asked, _referrals) = (null, null);
        LeaveEvent();
    }
}

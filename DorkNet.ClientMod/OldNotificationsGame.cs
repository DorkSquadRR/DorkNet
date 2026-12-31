// Notifications from the game's own models: one list for the kind on show,
// and a card of the game's to read each one and to press its buttons.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldNotificationsGame : IOldNotificationsData
{
    private const int Message = 1; // the list has headers too

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly OldPeopleDoings _doing = new();
    private readonly OldReading<Counts> _counts = new(2);
    private readonly HashSet<string> _named = new();
    private readonly HashSet<OldNotificationsGroup> _told = new(), _broken = new();
    private OldReading<IReadOnlyList<OldNotification>> _list = new(1);
    /// <summary>The game's own of what is on show.</summary>
    private Dictionary<string, (object Item, int At, int Header)> _items = new();
    private OldNotificationsGroup? _group;
    private int _sort;

    private sealed record Counts(bool Junior, int Chats, int[] Unread, int Clearable);

    private OldNotificationsGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, _ => { });
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("notifications", ui => new OldNotificationsMenu(new OldNotificationsGame(ui)));

    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("notifications: " + what, otherwise, read);
    private static void Attempt(Action<string?> done, Action act) => OldPeopleShared.Attempt("notifications", done, act);

    // ── The numbers ──

    private Counts Now => _counts.Get(Plex.Now(_ui), () => new(
        Or("my age", null, OldPeopleShared.Junior) ?? false,
        Or("unread chats", 0, () => OldPeopleShared.Whole(OldGame.Call(OldPeopleShared.Service("LCBDAJCENEE"), "HNPONALNNAD"))),
        Enum.GetValues<OldNotificationsGroup>().Select(group => Or("unread", 0, () =>
        {
            var (kind, part) = Of(group);
            return OldPeopleShared.Whole(OldGame.Static("OCGKOJMFLAI", "IPHLOLPHEFP", kind, part));
        })).ToArray(),
        Or("how many there are", 0, () => Old().Count() + New().Count())))!;

    /// <summary>The game's number for a kind, and for a part of it.</summary>
    private static (int Kind, int Part) Of(OldNotificationsGroup group) => group switch
    {
        OldNotificationsGroup.Activities => (1, 0),
        OldNotificationsGroup.ClubInvites => (1, 1),
        OldNotificationsGroup.EventInvites => (1, 2),
        OldNotificationsGroup.Friends => (2, 0),
        _ => (4, 0),
    };

    public bool Junior => Now.Junior;
    public int UnreadChats => Now.Chats;
    public int Unread(OldNotificationsGroup group) => Now.Unread[(int)group];
    public int Clearable => Now.Clearable;

    // ── The list ──

    public IReadOnlyList<OldNotification>? List(OldNotificationsGroup group)
    {
        var now = Plex.Now(_ui);
        _doing.Look(now);
        if (_group != group)
        {
            Leave();
            _group = group;
        }
        var list = _list.Get(now, () =>
        {
            if (_broken.Contains(group)) return null;
            var worked = false;
            var read = Or("a list", null, () => { var items = Read(group); worked = true; return items; });
            if (!worked) _broken.Add(group);
            return read;
        });
        return _sort == 0 ? list?.OrderByDescending(item => item.At).ToList() : list?.OrderBy(item => item.At).ToList();
    }

    private OldModel Model(OldNotificationsGroup group) => _models.Need("List", "WatchNotificationsModel", it =>
    {
        var (kind, part) = Of(group);
        OldGame.Set(it, "DontGenerateHeaders", true);
        OldGame.Call(it, "SetCurrentCategory", kind, part, true); // true: the kind it had before stays unread
    });

    private object Card(string name) => _models.Need(name, "WatchNotificationCardModel", _ => { }).It;

    private IReadOnlyList<OldNotification>? Read(OldNotificationsGroup group)
    {
        var model = Model(group);
        if (!model.Ready) return null;
        var (card, found, items) = (Card("Reader"), new List<OldNotification>(), new Dictionary<string, (object, int, int)>());
        var at = -1;
        foreach (var entry in OldGame.Items(model.Get("Notifications")))
        {
            at++;
            if (OldPeopleShared.Whole(OldGame.Call(entry, "LIGOFFHEJJO")) != Message || OldGame.Call(entry, "CKNFHEKNEMN") is not { } item) continue;
            var id = $"{OldPeopleShared.Whole(OldGame.Call(item, "LJODKLFAJPL"))}-{Convert.ToInt64(OldGame.Call(item, "FLNGDDMDIIE"))}";
            var header = OldPeopleShared.Whole(OldGame.Call(entry, "IMALCPCDMJJ"));
            if (!items.TryAdd(id, (item, at, header))) continue;
            if (_named.Add(id)) OldGame.Call(item, "AAHKLNEMMGL"); // loads the names in its text
            OldGame.Call(card, "Set", model.It, at, header, item, false);
            found.Add(Read(card, item, id, group));
        }
        _items = items;
        if (_told.Add(group)) Mod.Log.Msg($"[menus] notifications: {group}: {found.Count}, {model.Age:0.0} s after asking");
        return found;
    }

    private static OldNotification Read(object card, object item, string id, OldNotificationsGroup group)
    {
        string Text(string what) => OldGame.Get(card, what) as string ?? "";
        bool Is(string what) => OldGame.Get(card, what) is true;
        var picture = Is("HasRecNetImage") && Text("NotifRecNetImageName") is { Length: > 0 } name ? name : null;
        var can = Is("IsPrimaryButtonInteractable");
        var why = Text("PrimaryButtonLabelSubtext");
        return new()
        {
            Id = id,
            Title = Text("HeaderText"),
            Body = Text("BodyText"),
            Picture = picture,
            Banner = group == OldNotificationsGroup.Official ? picture : null,
            At = OldGame.Time(OldGame.Call(item, "KBPMBIJKBOM")) ?? DateTime.Now,
            Unread = !Is("IsRead"),
            Act = Is("ShowPrimaryButton") ? Text("PrimaryButtonLabel") : "",
            CantAct = can ? "" : why.Length > 0 ? why : "Not now",
            Second = Is("ShowSecondaryButton") && Is("IsSecondaryButtonInteractable") ? Text("SecondaryButtonLabel") : "",
            Leads = Lead(card) is null ? "" : group switch
            {
                OldNotificationsGroup.Friends => "Open profile",
                OldNotificationsGroup.ClubInvites => "Open club",
                OldNotificationsGroup.EventInvites => "Open event",
                _ => "Open",
            },
            Stays = !Is("CanNotificationBeDismissed"),
        };
    }

    private static object? Lead(object card) => OldGame.Get(card, "OnImageClicked") ?? OldGame.Get(card, "OnSlotClicked");

    public string? Problem(OldNotificationsGroup group) =>
        _broken.Contains(group) || _group == group && _models.Known("List")?.Failed == true ? "Your notifications couldn't be loaded. Check your connection and try again." : null;

    public void Refresh(OldNotificationsGroup group) => Attempt(_ => { }, () =>
    {
        _broken.Remove(group);
        if (_models.Known("List") is { Ready: true } model) OldGame.Call(model.It, "OnRefreshButtonPressed");
        else _models.Forget("List");
        Again();
    });

    public IReadOnlyList<string> Sorts(OldNotificationsGroup group) => new[] { "Newest first", "Oldest first" };
    public int Sort { get => _sort; set => _sort = value; }

    private void Again()
    {
        _list.Again();
        _counts.Again();
    }

    /// <summary>What was on show counts as read.</summary>
    private void Leave()
    {
        if (_models.Known("List") is { Ready: true } model) Or("marking as read", 0, () => { OldGame.Call(model.It, "FHEAPGFEBBC"); return 0; });
        _models.Forget("List");
        (_list, _group) = (new(1), null);
        _items.Clear();
        _counts.Again();
    }

    public void Close()
    {
        _doing.Clear();
        Leave();
        _models.Drop();
        _broken.Clear();
    }

    // ── What the buttons do ──

    /// <summary>A card of its own for one of them: the game holds on to it
    /// until the answer is there.</summary>
    private object? CardOf(string id)
    {
        if (!_items.TryGetValue(id, out var known) || _models.Known("List") is not { } model) return null;
        var card = Card("Card " + id);
        OldGame.Call(card, "Set", model.It, known.At, known.Header, known.Item, false);
        return card;
    }

    public void Act(IReadOnlyCollection<string> ids, bool second, Action<string?> done) => Attempt(done, () =>
    {
        var (left, problem) = (ids.Count, (string?)null);
        foreach (var id in ids)
        {
            if (CardOf(id) is not { } card) { One("This notification is gone."); continue; }
            OldPeopleShared.Then(_ui, OldGame.Call(card, second ? "OnSecondaryButtonClicked" : "OnPrimaryButtonClicked"), why =>
            {
                _models.Forget("Card " + id);
                One(why);
            });
        }

        void One(string? why)
        {
            problem ??= why;
            if (--left > 0) return;
            Again();
            done(problem);
        }
    });

    public void Dismiss(IReadOnlyCollection<string> ids, Action<string?> done) => Attempt(done, () =>
    {
        foreach (var id in ids)
            if (CardOf(id) is { } card) OldGame.Call(card, "DismissNotification");
        _doing.Add(Plex.Now(_ui), () =>
        {
            _list.Again();
            return !ids.Any(_items.ContainsKey);
        }, problem =>
        {
            foreach (var id in ids) _models.Forget("Card " + id);
            Again();
            done(problem);
        });
    });

    // What the game keeps itself, and what the server keeps.
    private static IEnumerable<object> Old() => OldGame.Items(OldGame.Static("CMCDFODMFMA", "JJHJDFFOFGC"));
    private static IEnumerable<object> New() => OldGame.Items(OldGame.Static("PDNMHAFBHIB", "JJHJDFFOFGC"));

    public void ClearAll(Action<string?> done) => Attempt(done, () =>
    {
        var type = OldGame.Type("PJOHFELEBIH");
        var old = Activator.CreateInstance(OldGame.ListOf(type))!;
        foreach (var message in Old().ToList()) OldGame.Call(old, "Add", Game.As(message, type));
        OldGame.Static("CMCDFODMFMA", "BLCBGKLCNDO", Game.As(old, OldGame.ListOf(type, "IReadOnlyList")));

        var ids = Activator.CreateInstance(OldGame.ListOf(typeof(long)))!;
        foreach (var message in New().ToList()) OldGame.Call(ids, "Add", Convert.ToInt64(OldGame.Call(message, "GLOINNGDHIG")));
        OldPeopleShared.Then(_ui, OldGame.Static("PDNMHAFBHIB", "BLCBGKLCNDO", Game.As(ids, OldGame.ListOf(typeof(long), "IEnumerable"))), problem =>
        {
            Again();
            done(problem);
        });
    });

    public void Follow(string id) => Attempt(_ => { }, () =>
    {
        if (CardOf(id) is { } card && Lead(card) is { } open) OldGame.Call(open, "Invoke");
    });
}

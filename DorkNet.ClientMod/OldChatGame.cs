// The chats, from the game's own chat services.
//
// The game keeps the threads and their messages by itself: it loads the list
// when one signs in, and adds what arrives. So this looks at its objects twice
// a second and asks for more only when a chat is opened. Messages are sent with
// the request the new page uses, which tells for certain how it ended, also
// when the watch was closed in between.
//
// The server never says that a message was deleted. A chat that stays open
// is therefore loaded anew every minute.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed partial class OldChatGame : IOldChatData
{
    private const string Trouble = "That didn't work. Try again in a moment.";
    private const string NotLoaded = "This chat couldn't be loaded. Check your connection and try again.";
    private const string Chats = "LCBDAJCENEE", Requests = "DLKKMKPJIAL", Contents = "DFNJECDACFF", ThreadType = "JNMKLHDFPOJ";
    private const float Patience = 20, ReloadSeconds = 60, StepSeconds = 0.25f, ListSeconds = 1, PeopleSeconds = 5;
    private const int AtOnce = 100, OlderAtOnce = 30, MostPictures = 4;
    private const int FromProfile = 11, Elsewhere = 0; // the game counts where chats are opened from
    private const int ChatNews = 1, Holder = -20301; // the kind of notification, and a number to hold it back under

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<string, object> _services = new();
    private readonly HashSet<string> _told = new();

    // The list
    private readonly Dictionary<long, object> _threads = new();
    private readonly Dictionary<long, Row> _rows = new();
    private readonly Dictionary<long, long> _left = new();
    private readonly OldReading<IReadOnlyList<OldChatThread>> _players = new(ListSeconds), _clubChats = new(ListSeconds);
    private OldAnswer? _loading, _clubs;
    private float _loadingSince;
    private bool _loaded;
    private string? _listProblem;
    private Dictionary<long, (string Name, string? Picture)>? _clubsKnown;

    // The chat on show
    private Open? _open;
    private bool _holding;

    /// <summary>A thread as it was last read.</summary>
    private sealed record Row(OldChatThread Thread, string As, bool Whole, float Since);

    private sealed class Open
    {
        public long Id;
        public object? Raw;
        public OldAnswer? Loading, Recent, Older;
        public float Asked, Next, Reload;
        /// <summary>Grown: older messages were loaded, which loading anew would throw away.</summary>
        public bool Came, NoOlder, Grown, OlderFailed;
        public string? Problem;
        public Dictionary<long, Held> Held = new();
        public readonly OldReading<OldChatThread> Thread = new();
        public readonly OldReading<IReadOnlyList<OldChatMessage>> Messages = new();
        public readonly OldReading<IReadOnlyList<OldChatPerson>> Members = new(PeopleSeconds), Friends = new(PeopleSeconds);
    }

    private OldChatGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, _ => { });
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("chat", ui => new OldChatMenu(new OldChatGame(ui)));

    private float Now => Plex.Now(_ui);

    /// <summary>One of the game's services, by its interface.</summary>
    private object Service(string type)
    {
        if (_services.TryGetValue(type, out var known)) return known;
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL") ?? throw new InvalidOperationException("the game has no services yet");
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return _services[type] = find.MakeGenericMethod(OldGame.Type(type)).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException($"there is no {type} yet");
    }

    /// <summary>For what a chat can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("chat: " + what, otherwise, read);

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static long Long(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0L);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;

    /// <summary>Once each, for the log. No names and no texts in there.</summary>
    private void Tell(string what)
    {
        if (_told.Add(what.Split(':')[0])) Mod.Log.Msg("[menus] chat: " + what);
    }

    // ── The list ──

    public bool HasClubChats => _clubChats.Get(Now, () => Read(true)) is { Count: > 0 };

    /// <summary>The new page offers it to everyone too; the server decides.</summary>
    public bool CanStartChats => true;
    public string? ListProblem => _listProblem;

    public IReadOnlyList<OldChatThread>? Threads(bool clubs)
    {
        if (clubs) return _clubChats.Get(Now, () => Read(true));
        if (_listProblem is not null) return null;
        return _players.Get(Now, () =>
        {
            var threads = Read(false);
            if (threads.Count > 0 || _loaded) { Tell($"the list: {threads.Count} chats"); return threads; }
            // None yet, or none at all: only loading it tells.
            if (_loading is null) Reload();
            else if (_loading.Done || Now - _loadingSince > Patience)
            {
                if (_loading.Done && !_loading.Failed) _loaded = true;
                else _listProblem = "Your chats couldn't be loaded. Check your connection and try again.";
                _loading = null;
            }
            return _loaded ? Read(false) : null;
        });
    }

    public void RetryList()
    {
        _listProblem = null;
        _loading = null;
        _players.Again();
    }

    private void Reload()
    {
        _loadingSince = Now;
        _loading = new OldAnswer(OldGame.Call(OldGame.As(Service(Chats), "GOHNFBIFKCC"), "AEMEBIAHOED")!);
    }

    private IReadOnlyList<OldChatThread> Read(bool clubs)
    {
        var found = new List<(long Last, OldChatThread Thread)>();
        foreach (var raw in OldGame.Items(OldGame.Call(Service(Chats), clubs ? "KLMOEBJIEOA" : "CCHHMFPGPIE")))
        {
            var id = Long(OldGame.Call(raw, "AABPKEDIBFM"));
            var last = Long(OldGame.Call(raw, "FIPMEBIGFLH"));
            _threads[id] = raw;
            if (_left.TryGetValue(id, out var then) && last <= then) continue;
            // One that can't be read costs its row, not the list.
            if (Or("a row", null, () => InList(raw, id, last)) is { } thread) found.Add((last, thread));
        }
        return found.OrderByDescending(t => t.Last).Select(t => t.Thread).ToList();
    }

    /// <summary>The list may have a hundred chats, so each is only read anew
    /// when something about it changed.</summary>
    private OldChatThread InList(object raw, long id, long last)
    {
        var state = $"{last} {OldGame.Call(raw, "NEMFLELDHKM")} {OldGame.Call(raw, "LDNCGKAJOGO")} {OldGame.Call(raw, "GCGMNABFLGL")} {OldGame.Call(raw, "NLNIIJHKFMF")}";
        _rows.TryGetValue(id, out var before);
        if (before is not null && before.As == state && (before.Whole || Now - before.Since > Patience)) return before.Thread;
        var thread = ThreadFrom(raw, id, out var whole);
        if (OldGame.Call(raw, "CHIMEBIOPCI") is { } latest)
        {
            var held = new Held(latest, Now);
            if (_previews.TryGetValue(id, out var known) && WatchUi.Same(known.Raw, latest)) held = known;
            _previews[id] = held;
            whole &= Or("a last message", true, () => Fill(held));
            thread.Time = held.Message.Time;
            thread.Preview = Preview(held.Message);
        }
        _rows[id] = new(thread, state, whole, before?.As == state ? before.Since : Now);
        return thread;
    }

    private readonly Dictionary<long, Held> _previews = new();

    private static string Preview(OldChatMessage message) =>
        message.Deleted ? "Message Deleted" : message.Party is not null ? message.Party.Text
        : message.Text.Length > 0 ? message.Text : message.Cards.Count > 0 ? message.Cards[0].Name : message.Photo is not null ? "Photo" : "";

    /// <param name="whole">Whether everything about it was known already.</param>
    private OldChatThread ThreadFrom(object raw, long id, out bool whole)
    {
        whole = true;
        var club = OldGame.Call(raw, "OJMKEHOEPEO") is true;
        var others = Players(raw).Where(player => player != OldPlayers.Me).ToList();
        // Made up of the members' names, which it keeps even if they weren't known then.
        var name = OldGame.Call(raw, "EFHLCPIOEGE", false) as string ?? "";
        if (name.Length == 0 || name.Contains("[Unknown]")) name = OldGame.Call(raw, "EFHLCPIOEGE", true) as string ?? "";
        if (name.Contains("[Unknown]")) whole = false;
        var thread = new OldChatThread
        {
            Id = id,
            Name = name.Length > 0 ? name : "Chat",
            Club = club,
            Person = !club && others.Count == 1 ? others[0] : 0,
            // A chat that was just made has no message, and the game breaks when it is asked about it.
            Unread = OldGame.Call(raw, "CHIMEBIOPCI") is not null && OldGame.Call(raw, "PDFOMLCGPGD") is true ? Math.Max(1, Whole(OldGame.Call(raw, "GFADMENKKAG"))) : 0,
            Snoozed = OldGame.Call(raw, "LDNCGKAJOGO") is true,
            Favorite = OldGame.Call(raw, "GCGMNABFLGL") is true,
        };
        if (club)
        {
            if (Clubs() is not { } clubs) whole = false;
            else if (OldGame.Maybe(OldGame.Call(raw, "BLBABPJPBCG")) is long of && clubs.TryGetValue(of, out var known))
                (thread.Name, thread.Pictures) = (known.Name.Length > 0 ? known.Name : thread.Name, new[] { known.Picture });
            return thread;
        }
        var pictures = new List<string?>();
        foreach (var other in others.Take(MostPictures))
        {
            pictures.Add(OldPlayers.Find(other, out var loading)?.Picture);
            if (loading) whole = false;
        }
        thread.Pictures = pictures;
        return thread;
    }

    private static List<long> Players(object raw)
    {
        var players = OldGame.Call(raw, "BMMKIGFPCNP");
        return players is null ? new() : OldGame.Items(players).Select(Long).Distinct().ToList();
    }

    /// <summary>Names and pictures of my clubs; null while loading.</summary>
    private Dictionary<long, (string Name, string? Picture)>? Clubs()
    {
        if (_clubsKnown is not null) return _clubsKnown;
        return Or("my clubs", _clubsKnown = null, () =>
        {
            _clubs ??= new OldAnswer(OldGame.Static("IKMMOCKDKAF", "CKPGDOGLMOC")!);
            if (!_clubs.Done) return null;
            var clubs = new Dictionary<long, (string, string?)>();
            foreach (var club in OldGame.Items(_clubs.As(OldGame.ListOf(OldGame.Type("FOIJDINBPFG")))))
                clubs[Long(OldGame.Call(club, "BLBABPJPBCG"))] = (Words(club, "PBPGPHMFGHP"), Image(club, "MFCEAGJKKJL"));
            return _clubsKnown = clubs;
        });
    }

    /// <summary>After something changed, so that it shows at once.</summary>
    private void Again(long chat)
    {
        _rows.Remove(chat);
        _players.Again();
        _clubChats.Again();
        if (_open?.Id != chat) return;
        _open.Thread.Again();
        _open.Messages.Again();
        _open.Members.Again();
        _open.Friends.Again();
    }

    // ── A chat ──

    public void Find(bool club, long id, Action<long, string?> done) => Attempt(problem => done(0, problem), () =>
    {
        if (!club && id == OldPlayers.Me) { done(0, "This is you. Pick someone else to chat with."); return; }
        var asked = club ? OldGame.Call(Service(Requests), "MBGBDIDMJKM", id) : OldGame.Call(Service(Chats), "GMDGOPDAAAL", (int)id, FromProfile);
        When(asked!, problem => done(0, problem == NoAnswer ? NotLoaded : problem), answer =>
            done(Take(answer), null), club ? "The chat of this club couldn't be opened." : "The chat with this player couldn't be opened.");
    });

    /// <summary>The thread in an answer; its id.</summary>
    private long Take(OldAnswer answer)
    {
        var raw = answer.As(OldGame.Type(ThreadType)) ?? throw new InvalidOperationException("no chat came");
        var id = Long(OldGame.Call(raw, "AABPKEDIBFM"));
        _threads[id] = raw;
        _left.Remove(id);
        Again(id);
        return id;
    }

    /// <summary>The chat, which begins to load the first time.</summary>
    private Open At(long chat)
    {
        if (_open?.Id != chat)
        {
            _models.Drop();
            _open = new Open { Id = chat };
            Load(_open);
        }
        Step(_open!);
        return _open!;
    }

    private void Load(Open open)
    {
        // With true it also replaces the messages it had with the server's.
        open.Loading = new OldAnswer(OldGame.Call(Service(Requests), "FBEJPIDLCMA", open.Id, true)!);
        (open.Asked, open.Problem) = (Now, null);
    }

    /// <summary>Goes on with what was asked for: the chat, its last hundred
    /// messages, older ones, and all of it again after a while.</summary>
    private void Step(Open open)
    {
        var now = Now;
        if (now < open.Next) return;
        open.Next = now + StepSeconds;
        bool Waiting(OldAnswer? answer) => answer is { Done: false } && now - open.Asked < Patience;

        if (Waiting(open.Loading) || Waiting(open.Recent) || Waiting(open.Older)) return;
        if (open.Loading is { } loading)
        {
            open.Loading = null;
            open.Reload = now + ReloadSeconds;
            if (!loading.Done || loading.As(OldGame.Type(ThreadType)) is not { } raw) { if (!open.Came) open.Problem = NotLoaded; return; }
            open.Raw = _threads[open.Id] = Kept(open.Id) ?? raw;
            // Without this mark the game thinks it has them all and answers with nothing.
            open.Recent = OldGame.Call(raw, "KCCBDNAOCJI") is true ? new OldAnswer(OldGame.Call(Service(Requests), "GONGKGLFJMG", open.Id)!) : null;
            if (open.Recent is null) (open.Came, open.NoOlder) = (true, false);
            else if (!open.Recent.Done) return;
        }
        if (open.Recent is { } recent)
        {
            open.Recent = null;
            var came = Count(recent);
            if (came is null && !open.Came) { open.Problem = NotLoaded; return; }
            open.Came = true;
            if (came is { } number)
            {
                open.NoOlder = number < AtOnce;
                Tell($"messages: {number} more came, {now - open.Asked:0.0} s after asking");
            }
            open.Messages.Again();
            open.Thread.Again();
        }
        if (open.Older is { } older)
        {
            open.Older = null;
            if (Count(older) is { } more) (open.NoOlder, open.Grown) = (more == 0, true);
            else open.OlderFailed = true;
            open.Messages.Again();
        }
        if (open.Came && !open.Grown && now >= open.Reload && !_sends.Any(s => s.Chat == open.Id)) Load(open);
    }

    /// <summary>The game's own copy of a chat. What just came was only
    /// copied into it: alerts and favorites change here, not in the answer.</summary>
    private object? Kept(long chat) => Or("the chat that is kept", null, () =>
        new OldAnswer(OldGame.Call(Service(Requests), "FBEJPIDLCMA", chat, false)!) is { Done: true, Failed: false } known ? known.As(OldGame.Type(ThreadType)) : null);

    private static int? Count(OldAnswer answer) =>
        answer.Done && !answer.Failed ? OldGame.Items(answer.As(OldGame.ListOf(OldGame.Type("RecNet.ChatMessage")))).Count() : null;

    private object? RawOf(long chat) => _open?.Id == chat && _open.Raw is { } raw ? raw : _threads.GetValueOrDefault(chat);

    public OldChatThread? Thread(long chat) => At(chat).Thread.Get(Now, () =>
    {
        if (RawOf(chat) is not { } raw) return null;
        var thread = ThreadFrom(raw, chat, out _);
        // False when the only other player is ignored or ignores me.
        if (Or("who may write", true, () => OldGame.Call(Service(Contents), "OCCFIIHFCDF", raw) is true) is false) thread.CantWrite = "You can't send messages in this chat.";
        return thread;
    });

    public string? Problem(long chat) => At(chat).Problem;

    public void Retry(long chat)
    {
        if (_open?.Id == chat) _open = null;
    }

    public IReadOnlyList<OldChatMessage>? Messages(long chat)
    {
        var open = At(chat);
        // While it loads anew, what was there stays.
        return open.Messages.Get(Now, () => open.Loading is null && open.Recent is null && open.Came && open.Raw is { } raw ? MessagesIn(open, raw) : null);
    }

    private IReadOnlyList<OldChatMessage> MessagesIn(Open open, object raw)
    {
        var held = new Dictionary<long, Held>();
        foreach (var message in OldGame.Items(OldGame.Call(raw, "LPMEKIBJFAG")))
        {
            var id = Long(OldGame.Call(message, "FMHFMBCCPAE"));
            if (id <= 0) continue;
            held[id] = open.Held.TryGetValue(id, out var known) && WatchUi.Same(known.Raw, message) ? known : new Held(message, Now);
            // One that can't be read costs only itself.
            var one = held[id];
            Or("a message", false, () => Fill(one));
        }
        open.Held = held;
        var messages = held.OrderBy(m => m.Key).Select(m => m.Value.Message).ToList();
        foreach (var sent in _sends.Where(s => s.Chat == open.Id).ToList())
        {
            // Once the game has it too, its own takes over.
            if (sent.Shown.Id > 0 && held.ContainsKey(sent.Shown.Id)) { _sends.Remove(sent); continue; }
            if (sent.Until > 0 && Now > sent.Until)
            {
                _sends.Remove(sent);
                (open.Reload, open.Grown) = (0, false);
            }
            messages.Add(sent.Shown);
        }
        return messages;
    }

    public OldChatOlder Older(long chat)
    {
        var open = At(chat);
        return !open.Came || open.NoOlder ? OldChatOlder.None : open.Older is not null || open.Loading is not null || open.Recent is not null ? OldChatOlder.Loading
            : open.OlderFailed ? OldChatOlder.Failed : OldChatOlder.More;
    }

    public void LoadOlder(long chat)
    {
        var open = At(chat);
        if (open.Raw is not { } raw || open.Older is not null || open.Loading is not null || open.Recent is not null || open.NoOlder) return;
        // The game looks up the oldest message it has, and fails without one.
        if (!OldGame.Items(OldGame.Call(raw, "LPMEKIBJFAG")).Any()) { open.NoOlder = true; return; }
        (open.OlderFailed, open.Asked) = (false, Now);
        open.Older = new OldAnswer(OldGame.Call(Service(Requests), "FLGDEFNDNJN", raw, OlderAtOnce)!);
    }

    public void Showing(long chat)
    {
        if (chat == 0 || _open?.Id != chat)
        {
            _open = null;
            _models.Drop();
            _items.Clear(); // they came from models that are gone now
        }
        Hold(chat != 0);
    }

    /// <summary>As on the game's own chat page: no chat notifications as long
    /// as one is on show.</summary>
    private void Hold(bool on)
    {
        if (on == _holding) return;
        _holding = on;
        Or("holding notifications back", false, () =>
        {
            var manager = OldGame.Static("NotificationManager", "get_Instance");
            if (!_ui.Alive(manager)) return false;
            if (!on) { OldGame.Call(manager!, "ClearSuppressedWatchNotificationTypes", Holder); return true; }
            var kind = OldGame.Type("NotificationManager+CJIMJEIKDCJ");
            var kinds = Array.CreateInstance(kind, 1);
            kinds.SetValue(Enum.ToObject(kind, ChatNews), 0);
            OldGame.Call(manager!, "SuppressWatchNotificationTypes", Holder, kinds);
            return true;
        });
    }

    public void Read(long chat, long message)
    {
        if (RawOf(chat) is not { } raw || message <= Long(OldGame.Call(raw, "NEMFLELDHKM"))) return;
        OldGame.Call(Service(Requests), "APOBLBFHGNO", chat, message);
        Again(chat);
    }

    public IReadOnlyList<OldChatPerson>? Members(long chat)
    {
        var open = At(chat);
        return open.Members.Get(Now, () => RawOf(chat) is { } raw ? People(Players(raw), open.Asked) : null);
    }

    /// <summary>By name. Those who don't load in time are left out.</summary>
    private IReadOnlyList<OldChatPerson>? People(IEnumerable<long> ids, float since)
    {
        var (people, waiting) = (new List<OldChatPerson>(), false);
        foreach (var id in ids)
        {
            if (OldPlayers.Find(id, out var loading) is { } player) people.Add(Person(player));
            waiting |= loading;
        }
        return waiting && Now - since < Patience ? null : people.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static OldChatPerson Person(OldPlayer player) => new(player.Id, player.Name, player.Username, player.Picture);

    // ── What can be done with it ──

    public void Rename(long chat, string name, Action<string?> done) => Ask(chat, "BKNMPEEMNPB", name, done);
    public void Snooze(long chat, bool on, Action<string?> done) => Ask(chat, "GKIKBKFLCGB", on, done);
    public void Favorite(long chat, bool on, Action<string?> done) => Ask(chat, "DHKDPHCNLKD", on, done);

    public void Leave(long chat, Action<string?> done) => Ask(chat, "NOBFCCAJAEA", "LeaveChat", problem =>
    {
        // The game may keep it in its list until it's loaded again.
        if (problem is null && RawOf(chat) is { } raw) _left[chat] = Long(OldGame.Call(raw, "FIPMEBIGFLH"));
        _players.Again();
        done(problem);
    });

    private void Ask(long chat, string request, object with, Action<string?> done) => Attempt(done, () =>
        Judge(OldGame.Call(Service(Requests), request, chat, with)!, problem =>
        {
            Again(chat);
            done(problem);
        }));

    public void Delete(long chat, long message, Action<string?> done) => Attempt(done, () =>
    {
        if (_open?.Id != chat || !_open.Held.TryGetValue(message, out var held)) { done("Failed to delete message."); return; }
        Judge(OldGame.Call(Service(Requests), "JJDJIGMDPHD", held.Raw, Removed)!, problem =>
        {
            if (problem is null)
            {
                _deleted.Add(message);
                held.Message.Deleted = true;
                _previews.Remove(chat);
            }
            Again(chat);
            done(problem is null ? null : problem == NoAnswer ? problem : "Failed to delete message.");
        });
    });

    // ── Picking players ──

    private readonly OldReading<IReadOnlyList<OldChatPerson>> _friends = new(PeopleSeconds);

    public IReadOnlyList<OldChatPerson>? Friends(long chat)
    {
        if (chat == 0) return _friends.Get(Now, () => MyFriends(Array.Empty<long>()));
        var open = At(chat);
        return open.Friends.Get(Now, () => RawOf(chat) is { } raw ? MyFriends(Players(raw)) : null);
    }

    private IReadOnlyList<OldChatPerson> MyFriends(IReadOnlyCollection<long> without) =>
        OldGame.Items(OldGame.Call(Service(Chats), "DGJFCOKKCHF")).Select(account => Person(OldPlayers.From(account)))
            .Where(friend => !without.Contains(friend.Id)).OrderBy(friend => friend.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public void Start(IReadOnlyList<long> players, Action<long, string?> done) => Attempt(problem => done(0, problem), () =>
        When(OldGame.Call(Service(Chats), "IIGJMADFNKH", OldGame.List(players.Select(p => (int)p).ToArray()), Elsewhere)!,
            problem => done(0, problem), answer => done(Take(answer), null), "Failed to create chat."));

    /// <summary>One after the other, as the game does; it stops at the first
    /// who can't be added.</summary>
    public void Add(long chat, IReadOnlyList<long> players, Action<string?> done)
    {
        void Next(int i)
        {
            if (i == players.Count) { Over(null); return; }
            Attempt(Over, () => Judge(OldGame.Call(Service(Requests), "MPDEKNOGCFD", chat, (int)players[i])!, problem =>
            {
                if (problem is null || problem == Refused(AlreadyThere)) Next(i + 1);
                else Over(i == 0 ? problem : $"{(i == 1 ? "One player was" : i + " players were")} added. Then: {problem}");
            }));
        }
        void Over(string? problem)
        {
            // Nobody tells this client who is new in the chat.
            if (_open?.Id == chat) (_open.Reload, _open.Grown) = (0, false);
            Again(chat);
            done(problem);
        }
        Next(0);
    }

    // ── Not on this watch ──

    /// <summary>The game's emoji picker is part of its new pages.</summary>
    public bool EmojiAllowed => false;
    public void PickEmoji(Action<string> picked) { }

    /// <summary>So is writing down what is said.</summary>
    public bool? Dictating => null;
    public void Dictate(bool on) { }
    public string TakeDictated() => "";

    public void Close()
    {
        Showing(0);
        _services.Clear(); // others after signing in again
        _items.Clear();
        _players.Again();
        _clubChats.Again();
        (_clubs, _clubsKnown) = (null, null);
    }

    // ── Asking ──

    private const string NoAnswer = "Rec Room didn't answer. Check your connection and try again.";
    private const int AlreadyThere = 4, Removed = 255;

    /// <summary>What the chat server's numbers mean.</summary>
    private static string Refused(int result) => result switch
    {
        1 => "That isn't possible in this chat.",
        2 => "This chat isn't there anymore.",
        3 => "You aren't in this chat anymore.",
        AlreadyThere => "This player is in the chat already.",
        5 => "You can't message this player.",
        6 => "It has letters that can't be used.",
        7 => "This player left the chat less than 24 hours ago and can't be added yet.",
        8 => "Chat is full! Cannot add more players.",
        _ => Trouble,
    };

    /// <summary>A mistake before the question is out tells the player, too.</summary>
    private void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            Or<bool>("asking", false, () => throw ex);
            done(Trouble);
        }
    }

    /// <summary>What to do with an answer, at once if it's there already.
    /// One of the two is always called.</summary>
    /// <param name="wrong">Hears why nothing came.</param>
    private void When(object promise, Action<string?> wrong, Action<OldAnswer> came, string refused = Trouble)
    {
        void Then(OldAnswer? answer)
        {
            if (answer is null) { wrong(NoAnswer); return; }
            if (answer.Failed) { wrong(refused); return; }
            Attempt(wrong, () => came(answer));
        }
        var asked = new OldAnswer(promise);
        if (asked.Done) Then(asked); else OldWaiting.Then(_ui, asked, Then);
    }

    /// <summary>For requests answered with nothing but one of those numbers.</summary>
    private void Judge(object promise, Action<string?> done) => When(promise, done, _ =>
    {
        // OldAnswer.Number doesn't know the game's enums.
        var box = OldGame.Field(promise, "KGFIMLECODA");
        var small = Enum.GetUnderlyingType(OldGame.Type("MGGNHLHPHOF")) is var size && (size == typeof(byte) || size == typeof(sbyte));
        var at = box == IntPtr.Zero ? IntPtr.Zero : IL2CPP.il2cpp_object_unbox(box);
        var result = at == IntPtr.Zero ? 0 : small ? Marshal.ReadByte(at) : Marshal.ReadInt32(at);
        done(result == 0 ? null : Refused(result));
    });
}

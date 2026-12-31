// What is in the messages, and sending them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed partial class OldChatGame
{
    private const int TextKind = 0, PartyKind = 1, PhotoKind = 2;
    private const int RoomLink = 1, PlayerLink = 2, ImageLink = 3, EventLink = 4, ClubLink = 5;
    private const int MostParties = 3, LocalTime = 2;
    private const string PhotoType = "KLJOGJHBONK+ICOFKEGOGOD";

    /// <summary>Deleted from here. The server hands them out again as if
    /// nothing had happened.</summary>
    private readonly HashSet<long> _deleted = new();

    /// <summary>One of the game's messages and what we made of it. Names,
    /// pictures and links come in by and by.</summary>
    private sealed class Held
    {
        public readonly object Raw;
        public readonly OldChatMessage Message = new();
        public readonly float Since;
        public object? Details, Text;
        public DateTime? Sent;
        public OldAnswer? Photo;
        public int Kind;
        public bool Begun, Whole;
        public Held(object raw, float since) => (Raw, Since) = (raw, since);
    }

    /// <summary>Goes on with a message; true once there is nothing left to
    /// wait for.</summary>
    private bool Fill(Held held)
    {
        if (held.Whole) return true;
        var (message, raw) = (held.Message, held.Raw);
        if (!held.Begun) Begin(held);
        var waiting = false;
        if (message.Name.Length == 0 && !message.FromGame)
        {
            if (OldPlayers.Find(message.Sender, out waiting) is { } sender) (message.Name, message.Picture) = (sender.Name, sender.Picture);
            else if (!waiting) message.Name = "Unknown";
        }
        if (message.Deleted) return held.Whole = !waiting;
        if (held.Kind == PartyKind) { message.Party = Party(held); return false; } // that changes with the time
        if (held.Text is { } text)
        {
            var answer = new OldAnswer(text);
            if (answer.Done)
            {
                held.Text = null;
                message.Text = Or("a text", "", () => Said(text));
                message.Cards = Or("links in a text", message.Cards, () => Links(held));
                // A room by itself is told by its card.
                if (message.Cards.Count == 1 && Bare(message.Text) == Bare(message.Cards[0].Name)) message.Text = "";
            }
            else waiting = true;
        }
        if (held.Photo is { } photo)
        {
            if (photo.Done)
            {
                held.Photo = null;
                message.Photo = Or("a photo", null, () => photo.As(OldGame.Type(PhotoType)) is { } it ? Image(it, "LBODOGDPCIG") : null);
                if (message.Photo is null && message.Text.Length == 0) message.Text = "This photo can't be shown.";
            }
            else waiting = true;
        }
        return held.Whole = !waiting || Now - held.Since > Patience;
    }

    private void Begin(Held held)
    {
        var (message, raw) = (held.Message, held.Raw);
        held.Begun = true;
        message.Id = Long(OldGame.Call(raw, "FMHFMBCCPAE"));
        message.Sender = Long(OldGame.Call(raw, "MADOHJJBFKO"));
        message.Mine = OldGame.Call(raw, "KCOKCNDBEGB") is true;
        message.FromGame = OldGame.Call(raw, "IIOPJHPIGMC") is true;
        held.Sent = Sent(OldGame.Call(raw, "GIOEIMIENDI"));
        message.Time = held.Sent is { } at ? When(at.ToLocalTime()) : "";
        message.Deleted = _deleted.Contains(message.Id) || Whole(OldGame.Call(raw, "IKOLHMHNKKB")) == Removed;
        if (message.Deleted) return;
        // It arrives packed; this also finds out whether I may delete it.
        if (OldGame.Call(raw, "INDDELBABAI") is not true) OldGame.Call(Service(Contents), "PLMNJFMENNP", raw);
        message.CanDelete = OldGame.Call(raw, "LFFCOJBIONG") is true;
        held.Details = OldGame.Call(raw, "CODOJJGEBEM");
        if (held.Details is not { } details) return;
        held.Kind = Whole(OldGame.Call(details, "KHKLJPLJMKA"));
        if (held.Kind == PhotoKind)
        {
            var photo = OldGame.As(details, "RecRoom.Chat.Runtime.PhotoMessageDetails");
            held.Photo = Or("asking for a photo", null, () => new OldAnswer(OldGame.Static("KLJOGJHBONK", "OEMJLNIHPGC", Long(OldGame.Call(photo, "LBHOPGJDEPD")))!));
        }
        else if (held.Kind != PartyKind) held.Text = Or("asking for a text", null, () => OldGame.Static("GHMFHLKICPM", "IMFDCGBEDKG", raw));
    }

    /// <summary>When it was sent, in UTC.</summary>
    private static DateTime? Sent(object? time)
    {
        if (time is null) return null;
        if (Whole(OldGame.Call(time, "get_Kind")) == LocalTime) time = OldGame.Call(time, "ToUniversalTime")!;
        return OldGame.Time(time)?.ToUniversalTime();
    }

    private static string When(DateTime at)
    {
        var (clock, today) = (at.ToString("h:mm tt", CultureInfo.InvariantCulture), DateTime.Now.Date);
        return at.Date == today ? clock : at.Date == today.AddDays(-1) ? "Yesterday, " + clock
            : at.ToString(at.Year == today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture) + ", " + clock;
    }

    /// <summary>The words a promise brought, as they were typed.</summary>
    private static string Said(object promise)
    {
        if (new OldAnswer(promise).Failed) return "";
        var box = OldGame.Field(promise, "KGFIMLECODA");
        var text = box == IntPtr.Zero ? "" : IL2CPP.Il2CppStringToManaged(box) ?? "";
        if (text.Contains("&lt;noparse&gt;")) text = text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
        return OldChatText.Unmarked(text).Trim();
    }

    private static string Bare(string name) => name.Trim().TrimStart('^', '@', '%', '&', '#', '!', '~', '*', '$', '+');

    // ── Links ──

    private List<OldChatCard> Links(Held held)
    {
        var cards = new List<OldChatCard>();
        if (held.Kind != TextKind || held.Details is not { } details) return cards;
        var link = OldGame.Type("MHKBIECIPFI");
        if (OldGame.Call(OldGame.As(details, "RecRoom.Chat.Runtime.TextMessageDetails"), "KPGCELACFJD") is not { } set || Whole(OldGame.Call(set, "get_Count")) == 0) return cards;
        // A set can't be gone through from here, a list made of it can.
        var links = Activator.CreateInstance(OldGame.ListOf(link), Game.As(set, OldGame.ListOf(link, "IEnumerable")))!;
        foreach (var one in OldGame.Items(links))
        {
            var id = Long(OldGame.Call(one, "LAFDPONHNKK"));
            var of = OldGame.Call(one, "BNGGNPPJJPI");
            switch (Whole(OldGame.Call(one, "LIGOFFHEJJO")))
            {
                case PlayerLink when (Known(of, "MIMFEOHELNC") is { } account ? OldPlayers.From(account) : OldPlayers.Find(id)) is { } player: cards.Add(new(OldChatLink.Player, $"{id}", "@" + player.Username, "Player", player.Picture)); break;
                case RoomLink when Known(of, "NEMINAEBALC") is { } room: cards.Add(RoomCard(room)); break;
                case ClubLink when Known(of, "FOIJDINBPFG") is { } club: cards.Add(ClubCard(club)); break;
                case EventLink when Known(of, "HPIOAGDJHDH") is { } it: cards.Add(EventCard(it)); break;
                case ImageLink when Known(of, "ICOFKEGOGOD", PhotoType) is { } photo: held.Message.Photo ??= Image(photo, "LBODOGDPCIG"); break;
            }
        }
        return cards;
    }

    private static OldChatCard RoomCard(object room) => new(OldChatLink.Room, $"{Long(OldGame.Call(room, "JDMFAGDAABC"))}", "^" + Words(room, "PBPGPHMFGHP"), "Room", Image(room, "LBODOGDPCIG"));
    private static OldChatCard ClubCard(object club) => new(OldChatLink.Club, $"{Long(OldGame.Call(club, "BLBABPJPBCG"))}", Words(club, "PBPGPHMFGHP"), "Club", Image(club, "MFCEAGJKKJL"));
    private static OldChatCard EventCard(object it) => new(OldChatLink.Event, $"{Long(OldGame.Call(it, "GKPJOHLCEIB"))}", Words(it, "PBPGPHMFGHP"),
        OldGame.Time(OldGame.Call(it, "CNBPCNBBLLM")) is { } from ? When(from) : "Event", Image(it, "LBODOGDPCIG"));

    /// <summary>What a link leads to comes as any object. It's only taken for
    /// a room or the like if the game says it is one; anything else would crash.</summary>
    private static object? Known(object? it, string type, string? wrapper = null)
    {
        if (it is null) return null;
        for (var kind = IL2CPP.il2cpp_object_get_class(Game.Pointer(it)); kind != IntPtr.Zero; kind = IL2CPP.il2cpp_class_get_parent(kind))
            if (Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(kind)) == type) return OldGame.As(it, wrapper ?? type);
        return null;
    }

    // ── Party invites ──

    private OldChatParty Party(Held held)
    {
        var (message, name) = (held.Message, held.Message.Name.Length > 0 ? held.Message.Name : "A player");
        if (message.Mine) return new("You sent a party invite!", false);
        if (held.Sent is not { } sent || DateTime.UtcNow - sent > TimeSpan.FromMinutes(Lifetime)) return new($"{name} invited you to a party. The invite isn't valid anymore.", false);
        return Or("a party invite", new OldChatParty($"{name} wants you to join their party.", false), () =>
        {
            if (Sender(message.Sender) is not { Ready: true } sender) return new($"{name} wants you to join their party.", false);
            if (sender.Is("IsInPartyWithLocalPlayer")) return new($"You're in a party with {name}.", false);
            if (!sender.Is("IsJoinableFromChatPartyInvite") || sender.Get("PlayerPresence") is not { } presence) return new($"{name} wants you to join their party, but they can't be joined right now.", false);
            return OldGame.Call(presence, "EIIFPJAFLKD") is true ? new($"{name} wants you to join their party.", true)
                : new OldChatParty($"{name} wants you to join their party, but is on a different version of Rec Room.", false);
        });
    }

    private readonly HashSet<long> _senders = new();

    /// <summary>The model that knows where a player is and follows them. It
    /// goes with the chat; the list does without.</summary>
    private OldModel? Sender(long id)
    {
        if (_open is null) return null;
        var name = "Party " + id;
        if (_models.Known(name) is { } known) return known;
        _senders.RemoveWhere(other => _models.Known("Party " + other) is null);
        if (_senders.Count >= MostParties) return null;
        _senders.Add(id);
        return _models.Need(name, "RRUI.Data.AccountModel", it => OldGame.Call(it, "Set", (int)id, false, false, false, false, false, false, false, false, false, false, false));
    }

    /// <summary>How many minutes an invite is good for.</summary>
    private int Lifetime => _lifetime ??= Math.Max(1, Whole(OldGame.Call(Service(Requests), "BMGICFICCPN")));
    private int? _lifetime;

    public string? PartyQuestion
    {
        get
        {
            _parties ??= Or("whether there are party invites", false, () => OldGame.Call(Service("MIJGMBFDPDO"), "PKNLLPHBOKO", "party_invites_in_chat") is true);
            return _parties == true
                ? $"Would you like to invite all members of this chat to join a party with you? This invite will last for {Lifetime} minutes and will be accessible to all members of this chat." : null;
        }
    }

    private bool? _parties;

    public void InviteToParty(long chat, Action<string?> done) => Attempt(done, () =>
        Post(chat, Made("RecRoom.Chat.Runtime.PartyInviteMessageDetails", OldPlayers.Find(OldPlayers.Me)?.Name ?? ""), new() { Party = new("You sent a party invite!", false) }, done));

    public void JoinParty(long chat, long message, Action<string?> done) => Attempt(done, () =>
    {
        if (_open?.Id != chat || !_open.Held.TryGetValue(message, out var held) || Sender(held.Message.Sender) is not { Ready: true } sender
            || sender.Get("PlayerPresence") is not { } presence || OldGame.Call(presence, "BICDEJKNNKA") is not { } where)
        {
            done("This party can't be joined right now.");
            return;
        }
        var instance = Long(OldGame.Call(where, "BENNFKJBEPG"));
        When(OldGame.Call(Service("CAOCJPMJMDB"), "GCDEEOBDKHA", Long(OldGame.Call(where, "JDMFAGDAABC")))!, done, answer =>
        {
            var room = answer.As(OldGame.Type("NEMINAEBALC")) ?? throw new InvalidOperationException("no room came");
            var join = Made("BIJDMPMCDIG", held.Raw, (int)held.Message.Sender, room, instance);
            OldGame.Call(Service("HIHEDOIIHGG"), "BGHBMKHIIMK", OldGame.As(join, "GCEHICADKII"), null);
            done(null); // the watch closes on the way
        }, "This party can't be joined right now.");
    });

    private static object Made(string type, params object?[] with) =>
        Activator.CreateInstance(OldGame.Type(type), with) ?? throw new InvalidOperationException($"no {type} could be made");

    // ── Sending ──

    private const int MostInARow = 6;
    private const float InARowSeconds = 5, Pause = 60, Handover = 10;
    private const string Spam = "Don't spam! Wait a minute before sending another message.";

    /// <summary>On its way, or through but not in the game's list yet.</summary>
    private sealed class Sending
    {
        public long Chat;
        public OldChatMessage Shown = null!;
        public float Until;
    }

    private readonly List<Sending> _sends = new();
    private readonly Queue<float> _lately = new();
    private float _paused;
    private long _local;

    public void Send(long chat, string text, Action<string?> done) => Attempt(done, () =>
    {
        text = OldChatText.Unmarked(text).Trim();
        if (text.Length == 0) { done("This message is empty."); return; }
        // Plain words: the <noparse> marks are for the screen only, and other players would read them.
        Post(chat, Made("RecRoom.Chat.Runtime.TextMessageDetails", text, true), new() { Text = text }, done);
    });

    /// <summary>Packs a message and sends it. It shows right away; if it
    /// fails it's gone again, and the caller hears why.</summary>
    private void Post(long chat, object details, OldChatMessage shown, Action<string?> done)
    {
        if (_sends.Any(s => s.Chat == chat && s.Shown.Sending)) { done("Your last message is still on its way. Try again in a moment."); return; }
        if (RawOf(chat) is not { } raw) { done(NotLoaded); return; }
        if (TooFast()) { done(Spam); return; }

        var me = OldPlayers.Find(OldPlayers.Me);
        (shown.Id, shown.Mine, shown.Sending, shown.Time) = (--_local, true, true, When(DateTime.Now));
        (shown.Sender, shown.Name, shown.Picture) = (OldPlayers.Me, me?.Name ?? "", me?.Picture);
        var sending = new Sending { Chat = chat, Shown = shown };
        _sends.Add(sending);
        Again(chat);

        void Failed(string? problem)
        {
            _sends.Remove(sending);
            // Without an answer it may have got there all the same.
            if (problem == NoAnswer && _open?.Id == chat) (_open.Reload, _open.Grown) = (0, false);
            Again(chat);
            done(problem == NoAnswer ? "Rec Room didn't answer. Look if your message is there before you send it again." : problem);
        }

        const string failed = "Failed to send message";
        Attempt(Failed, () => When(OldGame.Call(Service(Contents), "DAFCLLGPIID", details)!, Failed, pack =>
        {
            var packed = pack.As(OldGame.Type("DLDKCILCKNA+KCAALHCNBEL")) ?? throw new InvalidOperationException("nothing was packed");
            var origin = Made("FNKELIDCFLA");
            OldGame.Call(origin, "GADFCCEMEOB", "ChatPage");
            When(OldGame.Call(Service(Requests), "AIMNKEOAGIN", chat, packed, origin, OldGame.Call(raw, "BMMKIGFPCNP"))!, Failed, answer =>
            {
                var response = answer.As(OldGame.Type("ANDECIOOJNB"));
                var result = response is null ? 0 : Whole(OldGame.Call(response, "KDKBOKACDNK"));
                if (result != 0) { Failed(result == 1 ? failed : Refused(result)); return; }
                if (response is not null && OldGame.Call(response, "NNMDNKHDCED") is { } sent) shown.Id = Long(OldGame.Call(sent, "FMHFMBCCPAE"));
                (shown.Sending, sending.Until) = (false, Now + Handover);
                Again(chat);
                done(null);
            }, failed);
        }, failed));
    }

    /// <summary>The rule of the new page: six in five seconds, then a minute's
    /// wait.</summary>
    private bool TooFast()
    {
        var now = Now;
        if (now < _paused) return true;
        while (_lately.Count > 0 && now - _lately.Peek() > InARowSeconds) _lately.Dequeue();
        if (_lately.Count >= MostInARow)
        {
            _paused = now + Pause;
            return true;
        }
        _lately.Enqueue(now);
        return false;
    }

    // ── Sharing ──

    private const float TypingSeconds = 0.6f;
    private const int MyRooms = 4, RecentRooms = 3, FavoriteRooms = 10;

    /// <summary>A list to share from, as far as it came.</summary>
    private sealed class Shelf
    {
        public OldAnswer? Answer;
        public string? Model, Problem;
        public float Asked;
        public OldReading<IReadOnlyList<OldChatItem>> Items = new(ListSeconds);
    }

    private readonly Dictionary<string, Shelf> _items = new();
    private readonly Dictionary<(OldChatShare Kind, string Id), object> _shareable = new();
    private (string Key, float Since) _typing;
    private string _asked = "";

    public IReadOnlyList<string> Lists(OldChatShare kind) => kind switch
    {
        OldChatShare.Room => new[] { "My Rooms", "Favorites", "Recent" },
        OldChatShare.Club => new[] { "My Clubs", "Popular Clubs" },
        OldChatShare.Event => new[] { "My Events", "Upcoming" },
        _ => new[] { "Photos" },
    };

    public string? ItemsProblem => _items.GetValueOrDefault(_asked)?.Problem;

    public void RetryItems()
    {
        if (_items.Remove(_asked, out var shelf) && shelf.Model is { } model) _models.Forget(model);
    }

    /// <summary>With words it searches all rooms, not just the open list.</summary>
    public IReadOnlyList<OldChatItem>? Items(OldChatShare kind, int list, string search)
    {
        var key = search.Length > 0 ? $"{kind} search {search}" : $"{kind} {list}";
        _asked = key;
        if (!_items.TryGetValue(key, out var shelf))
        {
            if (search.Length > 0)
            {
                if (_typing.Key != key) _typing = (key, Now);
                if (Now - _typing.Since < TypingSeconds) return null; // still typing
            }
            _items[key] = shelf = new Shelf { Asked = Now };
            if (kind == OldChatShare.Room && search.Length == 0) shelf.Model = "Rooms " + list;
            else shelf.Answer = Or("asking for things to share", null, () => new OldAnswer(AskFor(kind, list, search)));
        }
        if (shelf.Problem is not null) return null;
        return shelf.Items.Get(Now, () => Or("things to share", null, () => Shelved(shelf, kind, list)));
    }

    private static object AskFor(OldChatShare kind, int list, string search) => (kind switch
    {
        OldChatShare.Photo => OldGame.Static("KLJOGJHBONK", "JENIAPNJOFC", 0),
        OldChatShare.Club => OldGame.Static("IKMMOCKDKAF", list == 0 ? "CKPGDOGLMOC" : "KCHBOHBPFIO"),
        OldChatShare.Event => OldGame.Static("EMMAMFINMMJ", list == 0 ? "KICMJAJDBPA" : "HIHEFBMPOGC"),
        _ => OldGame.Static("IBEOONPEELF", "MOBJJDBNBMF", search, 0, AtOnce),
    })!;

    private IReadOnlyList<OldChatItem>? Shelved(Shelf shelf, OldChatShare kind, int list)
    {
        IEnumerable<object>? things;
        if (shelf.Model is { } name)
        {
            var model = _models.Need(name, "RRUI.Data.RoomListModel", it =>
            {
                OldGame.Set(it, "source", list switch { 0 => MyRooms, 1 => FavoriteRooms, _ => RecentRooms });
                OldGame.Set(it, "maximumResultCount", AtOnce);
            });
            things = model.Shown();
            if (things is null && (model.Failed || Now - shelf.Asked > Patience)) shelf.Problem = Missing(kind);
        }
        else
        {
            var type = kind switch { OldChatShare.Photo => PhotoType, OldChatShare.Club => "FOIJDINBPFG", OldChatShare.Event => "HPIOAGDJHDH", _ => "NEMINAEBALC" };
            var readOnly = kind == OldChatShare.Room || kind == OldChatShare.Club && list == 1;
            var came = shelf.Answer is { Done: true, Failed: false } answer ? answer.As(OldGame.ListOf(OldGame.Type(type), readOnly ? "IReadOnlyList" : "List")) : null;
            things = came is null ? null : OldGame.Items(came);
            if (came is null && (shelf.Answer is null or { Done: true } || Now - shelf.Asked > Patience)) shelf.Problem = Missing(kind);
        }
        if (things is null) return null;
        var items = things.Where(it => Allowed(kind, it)).Select(it => Item(kind, it)).ToList();
        Tell($"{kind} list: {items.Count} to share, {Now - shelf.Asked:0.0} s after asking");
        return items;
    }

    /// <summary>The game takes links to rooms that aren't public and to
    /// private events out of a message before it sends it, which would leave
    /// an empty one.</summary>
    private static bool Allowed(OldChatShare kind, object it) =>
        kind == OldChatShare.Photo || OldGame.Call(Made(LinkType(kind), it), "DBOODJALOMO") is true;

    private static string LinkType(OldChatShare kind) => kind switch
    {
        OldChatShare.Room => "KPKKAAPINFB",
        OldChatShare.Club => "HCIDOEBFKKJ",
        _ => "CNKGBANGGIE",
    };

    private static string Missing(OldChatShare kind) =>
        $"The {kind switch { OldChatShare.Photo => "photos", OldChatShare.Room => "rooms", OldChatShare.Club => "clubs", _ => "events" }} didn't load. Check your connection and try again.";

    private OldChatItem Item(OldChatShare kind, object it)
    {
        var item = kind switch
        {
            OldChatShare.Photo => new OldChatItem($"{Long(OldGame.Call(it, "ECKNNMEEKDJ"))}", "Photo", "", Image(it, "LBODOGDPCIG"), Whole(OldGame.Call(it, "DPBLLFOLCEA")) == 0),
            OldChatShare.Room => From(RoomCard(it), OldPlayers.Find(Long(OldGame.Call(it, "DPJMMBLGKGF"))) is { } maker ? "by " + maker.Name : ""),
            OldChatShare.Club => From(ClubCard(it), ""),
            _ => From(EventCard(it), null),
        };
        _shareable[(kind, item.Id)] = it;
        return item;
    }

    private static OldChatItem From(OldChatCard card, string? detail) => new(card.Id, card.Name, detail ?? card.Detail, card.Picture);

    public void Share(long chat, OldChatShare kind, OldChatItem item, string text, Action<string?> done) => Attempt(done, () =>
    {
        if (!_shareable.TryGetValue((kind, item.Id), out var it)) { done(Trouble); return; }
        text = OldChatText.Unmarked(text).Trim();
        if (kind == OldChatShare.Photo)
        {
            // A photo has no words of its own, so what was typed is a message
            // after it. If that fails the words are still in the field.
            Post(chat, Made("RecRoom.Chat.Runtime.PhotoMessageDetails", long.Parse(item.Id)), new() { Photo = item.Picture }, problem =>
            {
                if (problem is not null || text.Length == 0) done(problem);
                else Send(chat, text, second => done(second is null ? null : "The photo was sent, but not what you typed."));
            });
            return;
        }
        const string textType = "RecRoom.Chat.Runtime.TextMessageDetails";
        var details = text.Length > 0 ? Made(textType, text, true) : Made(textType);
        var card = kind switch
        {
            OldChatShare.Room => RoomCard(it),
            OldChatShare.Club => ClubCard(it),
            _ => EventCard(it),
        };
        OldGame.Call(details, "GDKBAOKJPMD", Made(LinkType(kind), it));
        Post(chat, details, new() { Text = text, Cards = new[] { card } }, done);
    });
}

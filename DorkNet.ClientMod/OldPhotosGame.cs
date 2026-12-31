// The photo menu's data, from the game. Lists and what one does to a photo go
// through its photo requests (KLJOGJHBONK); a photo with everything around it
// is its ImageModel, the one its new page reads from.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldPhotosGame : OldPhotosService, IOldPhotosData
{
    private const string Hidden = "Your account can't see what other players made.", Gone = "This photo isn't there anymore, or it's private.";
    private const int Nobody = 0, FromFeed = 109, FeedPart = 20, MostModels = 12;
    private const float PrintSeconds = 3;

    private readonly Dictionary<string, OldReading<OldPhotosPhoto>> _photos = new();
    private readonly Dictionary<long, OldReading<OldPhotosPost>> _posts = new();
    /// <summary>What was changed here, until the server says it.</summary>
    private readonly Dictionary<string, (bool On, int Count, float At)> _cheered = new();
    private readonly Dictionary<string, (OldPhotosSeen Seen, float At)> _seen = new();
    /// <summary>What this player deleted since the game started. The game keeps
    /// the lists it has for a while, with the deleted ones still in them.</summary>
    public static readonly HashSet<string> Deleted = new();
    private readonly Dictionary<string, long> _ids = new();
    private readonly List<string> _models = new();
    private OldReading<string> _here = new(2), _noCamera = new(2);
    private (Action<string?> Done, float Until)? _printing;

    private OldPhotosGame(OldWatchUi ui) : this(ui, new Said()) { }
    private OldPhotosGame(OldWatchUi ui, Said said) : base(ui, "photos", text => said.By?.Hear(text)) => said.By = this;

    /// <summary>Hears the messages before there is anyone to tell.</summary>
    private sealed class Said { public OldPhotosGame? By; }

    public static void Register() => OldMenusInGame.Add("photos", ui => new OldPhotosMenu(new OldPhotosGame(ui)));

    public override void Close()
    {
        Printed(null, false); // the player went elsewhere, or the watch is off already
        base.Close();
        _photos.Clear();
        _posts.Clear();
        _models.Clear();
    }

    // ── Lists ──

    public OldPhotosList<OldPhotosItem>? Photos(OldPhotosFrom from, string id, OldPhotosSort sort, bool ofMe)
    {
        if (from == OldPhotosFrom.Mine) return Show(MyShots(), sort);
        if (!long.TryParse(id, out var number)) return new() { Problem = "There are no photos to show here." };
        if (from == OldPhotosFrom.Player && number == Me) return Show(MyShots(), sort);
        if (!SeesCreations) return new() { Problem = Hidden };
        return from == OldPhotosFrom.Room
            ? Show(RoomShots(number, sort switch { OldPhotosSort.Cheers => MostCheers, OldPhotosSort.Oldest => OldestFirst, _ => NewestFirst }, ofMe ? PublicWithMe : Public), null)
            : Show(KeepAll($"photos player {number}", "photos of a player", () => Ask(ImageService, "HABDLCLPKMG", (int)number, NewestFirst), Image_, ReadShot), sort);
    }

    /// <param name="sort">Null for a list that comes in its order. A player's
    /// comes whole, and always the newest first.</param>
    private OldPhotosList<OldPhotosItem>? Show(OldPhotosHeld<Shot> held, OldPhotosSort? sort)
    {
        if (held.Items is null) return held.Problem is { } why ? new() { Problem = why, Retry = held.Again } : null;
        var shots = held.Arranged($"{sort} {Deleted.Count}", all =>
        {
            // One taken meanwhile moves the others on, into the next part.
            var there = all.Where(s => s.Name.Length > 0 && !Deleted.Contains(s.Name)).DistinctBy(s => s.Id);
            return sort switch { OldPhotosSort.Newest => there.OrderByDescending(s => s.Taken), OldPhotosSort.Oldest => there.OrderBy(s => s.Taken), OldPhotosSort.Cheers => there.OrderByDescending(s => s.Cheers), _ => there };
        });
        return new()
        {
            Items = new OldPhotosShown<OldPhotosItem>(shots.Count, i =>
            {
                var shot = shots[i];
                _ids[shot.Name] = shot.Id;
                return new(shot.Name, _cheered.TryGetValue(shot.Name, out var mine) && mine.At > held.Came ? mine.Count : shot.Cheers,
                    _seen.TryGetValue(shot.Name, out var seen) && seen.At > held.Came ? seen.Seen : Seen(shot.Access));
            }),
            HasMore = held.HasMore, More = held.More, Retry = held.Again,
        };
    }

    private static OldPhotosSeen Seen(int access) => access switch { 1 => OldPhotosSeen.Public, 2 => OldPhotosSeen.Friends, _ => OldPhotosSeen.Private };

    public string? NameOf(OldPhotosFrom from, string id)
    {
        if (!long.TryParse(id, out var number)) return null;
        return from == OldPhotosFrom.Room ? KeepOne($"room {number}", "a room", () => Ask(RoomService, "GCDEEOBDKHA", number), Room_, room => Text(room, "PBPGPHMFGHP")).Items?.FirstOrDefault()
            : OldPlayers.Find(number)?.Name;
    }

    public string? RoomHere => _here.Get(Now, () => Or("the room", "", () => SeesCreations && Here is > 0 and var room ? room.ToString(Words) : "")) is { Length: > 0 } here ? here : null;

    // ── One photo ──

    /// <summary>The game's model of a photo; the oldest go when there are many.</summary>
    private OldModel Model(string name, Action<object> set)
    {
        if (Models.Known(name) is { } known) return known;
        if (_models.Count >= MostModels)
        {
            Models.Forget(_models[0]);
            _models.RemoveAt(0);
        }
        _models.Remove(name);
        _models.Add(name);
        return Models.Need(name, "RRUI.Data.ImageModel", set);
    }

    private OldModel ModelOf(string photo) => Model("photo " + photo, it =>
        // Told apart by hand from the one that takes an id.
        it.GetType().GetMethod("Set", new[] { typeof(string), typeof(bool), typeof(bool) })!.Invoke(it, new object[] { photo, true, true }));

    public OldPhotosPhoto? Photo(string name)
    {
        if (_printing is { } printing && Now > printing.Until) Printed(null);
        if (!_photos.TryGetValue(name, out var reading)) _photos[name] = reading = new();
        return reading.Get(Now, () => Read(name));
    }

    private OldPhotosPhoto? Read(string name)
    {
        var model = ModelOf(name);
        if (!model.Ready || model.Get("Image") is not { } it) return null;
        Tell("a photo", 1, model.Age);
        var shot = ReadShot(it);
        _ids[name] = shot.Id;
        var (cheered, cheers) = Cheers(name, model);
        var seen = _seen.TryGetValue(name, out var set) && set.At > Now - model.Age ? set.Seen : Seen(shot.Access);
        var mine = model.Is("IsTakenByLocalPlayer");
        var room = Or("a photo's room", null, () => Place(model, "Room")?.TrimStart('^'));
        return new()
        {
            Name = name, Mine = mine, Seen = seen, Cheered = cheered, Cheers = cheers,
            Taker = shot.Taker > Nobody && OldPlayers.Find(shot.Taker) is { } taker ? Person(taker) : null,
            When = shot.Taken is { } taken ? Date(taken) : "",
            Room = room, RoomId = Id(it, "JDMFAGDAABC"), SomewherePrivate = room is null && Or("a photo's room", false, () => model.Is("HasRoomMetadata")),
            Event = Or("a photo's event", null, () => Place(model, "Event")), EventId = Id(it, "GKPJOHLCEIB"),
            Club = Or("a photo's club", null, () => Place(model, "Club")), ClubId = Id(it, "BLBABPJPBCG"),
            People = Or("who is in a photo", new List<OldPhotosPerson>(), () => OldGame.Items(model.Get("TaggedPlayers")).Select(OldPlayers.From).Select(Person).ToList()),
            // The game's own button for it is behind a test that is over.
            MayShare = false,
            MayUseAsPicture = Or("a photo as picture", false, () => model.Is("CanSelectAsProfileImage")),
            NoPrint = Or("printing", Trouble, () => model.Is("CanPrintImage") ? null : NoCamera ?? "You can't print photos in this room."),
        };
    }

    private static string Id(object it, string getter) => LongOrNone(it, getter) is > 0 and var id ? id.ToString(Words) : "";
    private static OldPhotosPerson Person(OldPlayer player) => new(player.Id, player.Name, player.Username, player.Picture);

    /// <summary>The room, event or club of a photo by name, if everyone may
    /// know it.</summary>
    private static string? Place(OldModel model, string what) => model.Is($"HasPublic{what}Metadata") && model.Text($"Public{what}Name") is { Length: > 0 } name ? name : null;

    private (bool On, int Count) Cheers(string name, OldModel model) => _cheered.TryGetValue(name, out var mine) && mine.At > Now - model.Age
        ? (mine.On, mine.Count) : (model.Is("HasLocalPlayerCheered"), Convert.ToInt32(model.Get("CheerCount") ?? 0));

    private static string Date(DateTime at)
    {
        var day = at.Day;
        var end = day is 11 or 12 or 13 ? "th" : (day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return $"{at.ToString("MMMM", Words)} {day}{end}{(at.Year == DateTime.Now.Year ? "" : " " + at.Year)}, {at.ToString("h:mm tt", Words)}";
    }

    public string? Problem(string name)
    {
        if (Deleted.Contains(name)) return "This photo was deleted.";
        if (Models.Known("photo " + name) is not { } model) return null;
        return model.Failed || model.Ready && model.Late && model.Get("Image") is null ? Gone : null;
    }

    public void Retry(string name)
    {
        Models.Forget("photo " + name);
        _photos.Remove(name);
    }

    // ── What one does to it ──

    /// <summary>The number the requests want, once the photo was on show.</summary>
    private long IdOf(string photo) => _ids.TryGetValue(photo, out var id) ? id : throw new InvalidOperationException("a photo without an id");

    private void Changed(string photo)
    {
        if (_photos.TryGetValue(photo, out var reading)) reading.Again();
        foreach (var post in _posts.Values) post.Again();
    }

    public void SetCheered(string photo, bool on, Action<string?> done)
    {
        // The feed has a model of its own for the same photo.
        var count = _photos.TryGetValue(photo, out var reading) && reading.Get(Now, () => null) is { } shown ? shown.Cheers
            : _posts.Values.Select(p => p.Get(Now, () => null)).FirstOrDefault(p => p?.Photo == photo)?.Cheers ?? 0;
        Do("cheering", done, () => Ask(ImageService, "BMMDHMCFPLD", IdOf(photo), on), () =>
        {
            _cheered[photo] = (on, Math.Max(0, count + (on ? 1 : -1)), Now);
            Changed(photo);
        });
    }

    public void SetPublic(string photo, bool on, Action<string?> done) =>
        Do("who can see a photo", done, () => Ask(ImageService, "PAFGLAIMFKK", photo, IdOf(photo), on ? Public : 0), () =>
        {
            _seen[photo] = (on ? OldPhotosSeen.Public : OldPhotosSeen.Private, Now);
            Changed(photo);
            Renew("photos ");
        });

    public void Delete(string photo, Action<string?> done) => Do("deleting a photo", done, () => Ask(ImageService, "IECIHHOLGDE", photo, IdOf(photo)), () =>
    {
        Deleted.Add(photo);
        Changed(photo);
    });

    public void UseAsPicture(string photo, Action<string?> done) => Do("a profile picture", done, () => Ask("OPMAPIOEIFG", "IHAEDFPNIFN", IdOf(photo)));

    /// <summary>The game takes out the camera, gets the photo and has it come
    /// out of there. It only says something when the camera isn't to be had;
    /// then it says so in the first moments.</summary>
    public void Print(string photo, Action<string?> done) => Attempt("printing", done, () =>
    {
        var model = ModelOf(photo);
        if (!model.Ready) { done(NotLoaded); return; }
        Printed(null, false);
        _printing = (done, Now + PrintSeconds);
        try { OldGame.Call(model.It, "PrintImage"); }
        catch { _printing = null; throw; }
    });

    private void Hear(string text)
    {
        if (_printing is not null) Printed(text);
    }

    private void Printed(string? problem, bool close = true)
    {
        if (_printing is not { } printing) return;
        _printing = null;
        printing.Done(problem);
        // The game would close the watch now, but looks for the new one.
        if (problem is null && close) Or("closing the watch", 0, () => { CloseWatch(); return 0; });
    }

    /// <summary>Not offered: see <see cref="OldPhotosPhoto.MayShare"/>.</summary>
    public void Share(string photo, Action<string?> done) => done("Photos can't be shared from here.");

    // ── The feed ──

    private OldPhotosHeld<long> FeedHeld() => Keep<long>("feed", "the feed", next =>
        OldGame.Call(OldGame.Static("IGIKMEENHAB", "CACMOHGLBAB")!, "PJGDPOLDBCJ", FeedPart, next is null, next, null) ?? throw new InvalidOperationException("no feed"), answer =>
    {
        // It comes in an envelope, whose type can't be asked safely.
        const int photo = 0;
        var envelope = answer.As(OldGame.Type("Il2CppSystem.Object")) ?? throw new InvalidOperationException("an empty answer");
        var at = OldGame.Field(envelope, "<AJMCBMHAJHK>k__BackingField");
        if (at == IntPtr.Zero) throw new InvalidOperationException("a feed without a value");
        var feed = Activator.CreateInstance(OldGame.Type("BDIFPHKLFKD"), at)!;
        return (OldGame.Items(OldGame.Call(feed, "PEDCIMGMMOL")).Where(i => Long(i, "LOJOJGMHALB") == photo).Select(i => Long(i, "PDHFKBFGCHC")).ToList(), OldGame.Call(feed, "PPMKICLEPCK") as string);
    });

    public OldPhotosList<OldPhotosPost>? Feed
    {
        get
        {
            if (!SeesCreations) return new() { Problem = Hidden };
            var held = FeedHeld();
            if (held.Items is null) return held.Problem is { } why ? new() { Problem = why, Retry = held.Again } : null;
            var ids = held.Arranged("", all => all.Distinct());
            return new() { Items = new OldPhotosShown<OldPhotosPost>(ids.Count, i => Post(ids[i])), HasMore = held.HasMore, More = held.More, Retry = held.Again };
        }
    }

    public void RefreshFeed()
    {
        foreach (var id in _posts.Keys) Models.Forget("post " + id);
        _models.RemoveAll(name => name.StartsWith("post ", StringComparison.Ordinal));
        _posts.Clear();
        FeedHeld().Again();
    }

    private OldPhotosPost Post(long id)
    {
        if (!_posts.TryGetValue(id, out var reading)) _posts[id] = reading = new();
        return reading.Get(Now, () => ReadPost(id)) ?? new();
    }

    private OldPhotosPost? ReadPost(long id)
    {
        var model = Model("post " + id, it => OldGame.Call(it, "Set", id, true, false));
        if (!model.Ready || model.Get("Image") is not { } it) return model.Failed || model.Ready && model.Late ? new() { Gone = true } : null;
        var shot = ReadShot(it);
        if (Deleted.Contains(shot.Name)) return new() { Gone = true };
        _ids[shot.Name] = shot.Id;
        var (cheered, cheers) = Cheers(shot.Name, model);
        var room = Or("a photo's room", null, () => Place(model, "Room")?.TrimStart('^'));
        return new()
        {
            Photo = shot.Name, When = shot.Taken is { } taken ? Ago(DateTime.Now - taken, taken) : "", Cheered = cheered, Cheers = cheers,
            Room = room, RoomId = Id(it, "JDMFAGDAABC"), MayGoTo = room is not null && LongOrNone(it, "JDMFAGDAABC") is > 0 and var there && there != Here,
        };
    }

    private static string Ago(TimeSpan ago, DateTime at)
    {
        static string Of(double n, string what) => (int)n == 1 ? $"1 {what} ago" : $"{(int)n} {what}s ago";
        return ago.TotalMinutes < 1 ? "Just now" : ago.TotalHours < 1 ? Of(ago.TotalMinutes, "minute") : ago.TotalDays < 1 ? Of(ago.TotalHours, "hour") : ago.TotalDays < 7 ? Of(ago.TotalDays, "day") : Day(at);
    }

    /// <summary>What the feed's own button does after its question.</summary>
    public void GoTo(OldPhotosPost post, Action<string?> done) => Do("going to a room", done, () =>
    {
        var make = OldGame.Type("KEKGANKBBAD").GetConstructors().First(c => c.GetParameters().Length == 3);
        var room = make.Invoke(new[] { long.Parse(post.RoomId, Words), true, Enum.ToObject(make.GetParameters()[2].ParameterType, FromFeed) });
        return OldGame.Call(Service("HIHEDOIIHGG"), "BGHBMKHIIMK", OldGame.As(room, "GCEHICADKII"), null) ?? throw new InvalidOperationException("no way there");
    });

    // ── The camera ──

    public string? NoCamera => _noCamera.Get(Now, () => Or("the camera", "", () => OldGame.Static("RecRoom.ShareCamera", "get_LocalPlayerCanUse") is false ? "You can't use the Share Camera here." : "")) is { Length: > 0 } why ? why : null;

    public void TakeOutCamera(Action<string?> done) => Attempt("the camera", done, () =>
    {
        if (OldGame.Static("RecRoom.ShareCamera", "LocalRequestTakeOutShareCamera", true, false, null) is not true) { done("You can't take out the Share Camera here."); return; }
        done(null);
        CloseWatch();
    });

    private void CloseWatch()
    {
        if (Ui.AnyWatch() is { } watch) OldGame.Call(OldGame.Get(watch, "WatchMenuProjector")!, "AuthorityCloseMenu");
    }
}

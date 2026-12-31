// The co-owners' side: what the pages of the new watch ask the server for when
// something is made, changed or deleted, and the shares of the earnings.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldRoomShopGame
{
    private const string NotHere = "Go to the room to change its shop.",
        PacksMissing = "The currency is saved, but not all of its packages. Edit it to see what is missing.";

    private static string PhotosOf(long room) => $"photos of room {room}";
    private static string SharesOf(long room) => $"shares of room {room}";

    public IReadOnlyList<string>? Pictures(string room)
    {
        const int newest = 0, thoseIMaySee = 0;
        var id = At(room).Id;
        return Fetch(PhotosOf(id), ListSeconds, _ => OldGame.Static("KLJOGJHBONK", "GDOJILIOCMJ", id, newest, thoseIMaySee, Maybe(typeof(int)), Maybe(typeof(int))),
            (answer, _) => answer.As(ListOf("KLJOGJHBONK+ICOFKEGOGOD")) is { } list ? OldGame.Items(list).Select(Image).OfType<string>().Distinct().Where(name => !OldPhotosGame.Deleted.Contains(name)).ToList() : null) as IReadOnlyList<string>;
    }

    /// <summary>The game's requests for making things are all for the room one is in.</summary>
    private bool MayChange(string room, Action<string?> done)
    {
        var at = At(room);
        var why = !at.Here ? NotHere : Here!.Running ? GameRunning : null;
        if (why is not null) done(why);
        return why is null;
    }

    public void Save(string room, OldRoomShopEdit edit, Action<string?> done) => Attempt(done, () =>
    {
        if (!MayChange(room, done)) return;
        var (picture, currency) = (edit.Picture ?? "", MaybeGuid(edit.Currency));
        if (edit.Kind == OldRoomShopKind.Key)
        {
            var promise = edit.Id.Length == 0 ? OldGame.Static(KeyServer, "JECDKDMFEOC", edit.Name, edit.About, edit.Price, picture, currency)
                : OldGame.Static(KeyServer, "LCBCPCHGKOJ", long.Parse(edit.Id), edit.Name, edit.About, edit.Price, picture, currency);
            Ask(promise, (answer, _) => answer.As(OldGame.Type("ONLIDBLNMCC")) is { } said ? KeyRefusal(Whole(OldGame.Call(said, "OMKACDDIFKH"))) : Trouble, done, _ => Shown());
            return;
        }
        var keeper = Keeper(GoodsKeeper) ?? throw new InvalidOperationException("the game has no consumables yet");
        var asked = edit.Id.Length == 0 ? OldGame.Call(keeper, "CreateRoomConsumableAsync", edit.Name, edit.About, picture, edit.Price, currency)
            : OldGame.Call(keeper, "EditRoomConsumableAsync", TheGuid(edit.Id), edit.Name, edit.About, picture, edit.Price, currency);
        Ask(asked, (answer, _) => answer.As(OldGame.Type("GFKDAADENEE")) is { } said ? GoodsRefusal(Whole(OldGame.Call(said, "OMKACDDIFKH"))) : Trouble, done, _ => Shown());

        void Shown() => Changed(room, edit.Kind, () => All(room, edit.Kind)?.Any(item => (edit.Id.Length == 0 || item.Id == edit.Id)
            && item.Name == edit.Name && item.About == edit.About && item.Price == edit.Price && item.Currency == edit.Currency) == true, done);
    });

    private IReadOnlyList<OldRoomShopItem>? All(string room, OldRoomShopKind kind) => kind == OldRoomShopKind.Key ? Keys(room) : Consumables(room);

    /// <summary>The managers hear of a change and tell everyone in the room.
    /// Should that take long, the list is asked for anew.</summary>
    private void Changed(string room, OldRoomShopKind kind, Func<bool> shows, Action<string?> done)
    {
        var anew = Now + SettleSeconds / 2;
        Once(() =>
        {
            (kind == OldRoomShopKind.Key ? _keys : _goods).Again();
            if (shows()) return true;
            if (Now < anew) return false;
            anew = float.MaxValue;
            if (kind == OldRoomShopKind.Key) OldGame.Call(Keeper(KeyKeeper)!, "GetRoomKeysForCurrentRoomForceReload");
            else OldGame.Call(Keeper(GoodsKeeper)!, "RefreshRoomConsumablesForCurrentRoom", true);
            Reload(kind == OldRoomShopKind.Key ? OldRoomShopPart.Keys : OldRoomShopPart.Consumables, room);
            return false;
        }, done);
    }

    public void WasBought(string room, OldRoomShopKind kind, string id, Action<bool?, string?> done)
    {
        void Failed(string? why) => done(null, why is null or Trouble ? "Couldn't find out whether players have bought it. Try again." : why);
        Attempt(Failed, () =>
        {
            var promise = kind == OldRoomShopKind.Key ? OldGame.Static(KeyServer, "CNMPBLHLCCG", long.Parse(id)) : OldGame.Static(GoodsServer, "NELKBJNABDH", TheGuid(id));
            Ask(promise, null, Failed, _ => done(OldGame.Unboxed(Value(promise!)) as bool? ?? throw new InvalidOperationException("neither yes nor no"), null));
        });
    }

    public void Delete(string room, OldRoomShopKind kind, string id, Action<string?> done) => Attempt(done, () =>
    {
        if (!MayChange(room, done)) return;
        if (Item(room, kind, id) is not { } item) { done(Gone); return; }
        var promise = kind == OldRoomShopKind.Key ? OldGame.Static(KeyServer, "CPJJDGKOMGE", long.Parse(id), MaybeGuid(item.Alias))
            : OldGame.Call(Keeper(GoodsKeeper) ?? throw new InvalidOperationException("the game has no consumables yet"), "DeleteRoomConsumableAsync", TheGuid(id));
        Ask(promise, (_, answer) => kind == OldRoomShopKind.Key ? KeyRefusal(Choice(answer)) : GoodsRefusal(Choice(answer)), done, _ =>
        {
            // Doors and buttons in the room keep what they are set to; the new pages save it then, too.
            Or("saving the room", 0, () =>
            {
                if (Keeper("RecRoom.Persistence.RoomPersistenceManager") is { } saver) OldGame.Call(saver, "AttemptRoomSaveIfGameNotRunning");
                return 0;
            });
            Changed(room, kind, () => All(room, kind)?.All(one => one.Id != id) == true, done);
        });
    });

    // ── Currencies ──

    public void SaveCurrency(string room, OldRoomShopCurrencyEdit edit, Action<string?, bool> done)
    {
        void Refused(string? why) => done(why, false);
        Attempt(Refused, () =>
        {
            if (!MayChange(room, Refused)) return;
            var mint = Keeper(Mint) ?? throw new InvalidOperationException("the game has no currencies yet");
            var had = Currencies(room)?.FirstOrDefault(c => c.Id == edit.Id)?.Packs ?? Array.Empty<OldRoomShopPack>();
            var promise = edit.Id.Length == 0 ? OldGame.Call(mint, "CreateCurrencyAsync", At(room).Id, edit.Name, edit.About, edit.DailyLimit, edit.Picture ?? "")
                : OldGame.Call(mint, "UpdateCurrencyAsync", TheGuid(edit.Id), edit.Name, edit.About, Maybe(typeof(long), edit.DailyLimit), edit.Picture ?? "");
            Ask(promise, null, Refused, answer =>
            {
                var id = edit.Id.Length > 0 ? edit.Id : GuidIn(answer.As(OldGame.Type(MoneyType)) ?? throw new InvalidOperationException("the new currency wasn't told"), "FNJBACBBECE");
                // One after the other: what sells is not left half changed by requests that overtake each other.
                var steps = new Queue<Func<object?>>();
                foreach (var gone in had.Where(p => edit.Packs.All(now => now.Id != p.Id))) steps.Enqueue(() => OldGame.Call(mint, "DeletePurchaseOfferAsync", TheGuid(gone.Id)));
                for (var i = 0; i < edit.Packs.Count; i++)
                {
                    var (pack, order) = (edit.Packs[i], i);
                    // The game names them with an id as well: players never see it.
                    if (pack.Id.Length == 0) steps.Enqueue(() => OldGame.Call(mint, "CreatePurchaseOfferAsync", TheGuid(id), $"{Guid.NewGuid()}", pack.Amount, pack.Price, order));
                    else if (had.FirstOrDefault(p => p.Id == pack.Id) != pack) steps.Enqueue(() => OldGame.Call(mint, "UpdatePurchaseOfferAsync", TheGuid(pack.Id), Maybe(typeof(long), pack.Amount), Maybe(typeof(long), pack.Price), Maybe(typeof(int), order)));
                }
                Next();

                void Next()
                {
                    if (steps.Count > 0) { Attempt(Half, () => Ask(steps.Dequeue()(), null, Half, _ => Next())); return; }
                    MoneyAgain(At(room).Id);
                    Once(() =>
                    {
                        _money.Again();
                        return Currencies(room)?.FirstOrDefault(c => c.Id == id) is { } now && now.Name == edit.Name && now.Packs?.Count == edit.Packs.Count;
                    }, Refused);
                }
            });

            void Half(string? why)
            {
                MoneyAgain(At(room).Id);
                done(PacksMissing, true);
            }
        });
    }

    // ── Earnings ──

    /// <summary>As the server has them, by account.</summary>
    private sealed record Shares(bool Equal, IReadOnlyDictionary<long, int> Percents);

    public OldRoomShopEarnings? Earnings(string room)
    {
        var at = At(room);
        return _earnings.Get(Now, () => Part(OldRoomShopPart.Earnings, "the shares", () =>
        {
            if (Details(at) is not { } details) return null;
            var maker = Long(OldGame.Call(details, "DPJMMBLGKGF"));
            var people = OldGame.Items(OldGame.Call(details, "AJPDJFIDPKC")).Where(role => Whole(OldGame.Call(role, "ELKGDPOBLNN")) >= CoOwner)
                .Select(role => Long(OldGame.Call(role, "ADDIBBGJMJO"))).Prepend(maker).Distinct().ToList();
            if (Fetch(SharesOf(at.Id), ListSeconds, _ => OldGame.Static("HPEBLAHNBLC", "FFAJKKMPAOC", at.Id), (answer, _) => ReadShares(answer, people), SharesPatience) is not Shares shares) return null;
            return new OldRoomShopEarnings(shares.Equal, people.Select(who =>
            {
                var player = OldPlayers.Find(who);
                return new OldRoomShopPerson($"{who}", player?.Name ?? "Loading…", player?.Picture, who == maker ? "Creator" : "Co-Owner", shares.Percents.GetValueOrDefault(who));
            }).ToList(), "On this server, tokens go to whoever made the key or consumable. The shares are saved, but not paid out.");
        }));
    }

    private static Shares? ReadShares(OldAnswer answer, IReadOnlyList<long> people)
    {
        const int custom = 1;
        if (answer.As(OldGame.Type("HGEPLGDEKKD")) is not { } said) return null;
        var percents = new Dictionary<long, int>();
        if (OldGame.Call(said, "OFDKJFDELFA") is { } all)
            foreach (var who in people)
                if (OldGame.Call(all, "ContainsKey", (int)who) is true) percents[who] = Whole(OldGame.Call(all, "get_Item", (int)who));
        return new(Whole(OldGame.Call(said, "KCABNPPNGBC")) != custom, percents);
    }

    public void SaveEarnings(string room, bool equal, IReadOnlyDictionary<string, int> percents, Action<string?> done) => Attempt(done, () =>
    {
        var at = At(room);
        if (!at.Here) { done(NotHere); return; }
        var shares = Activator.CreateInstance(OldGame.Type("Il2CppSystem.Collections.Generic.Dictionary`2").MakeGenericType(typeof(int), typeof(byte)))!;
        foreach (var (who, percent) in percents) OldGame.Call(shares, "Add", int.Parse(who), percent);
        Ask(OldGame.Static("HPEBLAHNBLC", "GCPGHHDNBBL", at.Id, equal ? 0 : 1, shares), null, done, _ =>
        {
            Again(SharesOf(at.Id));
            Once(() =>
            {
                _earnings.Again();
                return Earnings(room) is { } now && now.Equal == equal && (equal || now.People.All(p => percents.GetValueOrDefault(p.Id) == p.Percent));
            }, done);
        });
    });
}

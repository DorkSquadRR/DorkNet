// Buying and using what a room sells. The server only sells at the price it is
// told, so nothing costs more than the button said. It takes no coupons for
// what rooms sell.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed partial class OldRoomShopGame
{
    private const string Trouble = "That didn't work. Try again in a moment.", Silence = "The server didn't answer. Look at your list first before you try again.", Gone = "This isn't in the room any more.",
        OtherPrice = "The price has changed. Look at the new one and try again.";
    private const float SettleSeconds = 5, LookSeconds = 0.3f;
    private const int LongestReason = 200;

    /// <summary>Something that is done, but that the lists don't show yet.</summary>
    private sealed record Settling(Func<bool> Shows, float Until, Action Then);

    private readonly List<Settling> _settling = new();
    private float _nextLook;

    public long? Tokens
    {
        get
        {
            if (Now < _tokensUntil) return _tokens;
            _tokensUntil = Now + 0.5f;
            return _tokens = Or("tokens", _tokens, () => OldGame.Maybe(OldGame.Static(Till, "CELHNIHHGLJ", TokenKind, null)) as long?);
        }
    }

    public OldRoomShopSaving? Saving(string room, OldRoomShopKind kind, string id) => null;

    // ── Answers ──

    /// <summary>The menu waits for each answer, so there always is one.</summary>
    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] room shop: a button failed: {ex.GetType().Name}: {ex.Message}");
            done(Trouble);
        }
    }

    /// <summary>What the server says, unless that's only for programmers.</summary>
    private static string Reason(string? text) => text is { Length: > 0 and <= LongestReason } && text.IndexOfAny(new[] { '{', '<', '_' }) < 0 && text.Contains(' ') ? text : Trouble;

    /// <summary>Waits for an answer, says what is wrong with it, and goes on
    /// if nothing is.</summary>
    /// <param name="wrong">Reads a refusal from an answer that arrived.</param>
    private void Ask(object? promise, Func<OldAnswer, object, string?>? wrong, Action<string?> done, Action<OldAnswer> then)
    {
        if (promise is null) { done(Trouble); return; }
        OldWaiting.Then(_ui, new OldAnswer(promise), answer => Attempt(done, () =>
        {
            if (answer is null)
            {
                foreach (var what in _asked.Keys.ToList()) Again(what); // it may have worked all the same
                done(Silence);
                return;
            }
            if (answer.Failed) { done(Reason(Or("the server's reason", "", () => answer.Problem))); return; }
            if (wrong?.Invoke(answer, promise) is { } why) { done(why); return; }
            then(answer);
        }));
    }

    /// <summary>Answers once the lists show it. That they take long is no failure.</summary>
    private void Once(Func<bool> shows, Action<string?> done) => _settling.Add(new(shows, Now + SettleSeconds, () => done(null)));

    private void Settle()
    {
        if (_settling.Count == 0 || Now < _nextLook) return;
        _nextLook = Now + LookSeconds;
        foreach (var one in _settling.ToList())
        {
            if (Now < one.Until && !Or("whether something shows yet", true, one.Shows)) continue;
            _settling.Remove(one);
            one.Then();
        }
    }

    private static IntPtr Value(object promise) => OldGame.Field(promise, "KGFIMLECODA");

    /// <summary>What a promise of one of the game's enums came to.</summary>
    private static int Choice(object promise) => Value(promise) is var box && box != IntPtr.Zero ? Marshal.ReadInt32(IL2CPP.il2cpp_object_unbox(box)) : throw new InvalidOperationException("the answer is empty");

    /// <summary>The managers answer with whether it worked, and what to tell the player.</summary>
    private static string? Refusal(object promise)
    {
        var box = Value(promise);
        if (box == IntPtr.Zero) return Trouble;
        if (OldGame.Unboxed(Inside("Item1")) is true) return null;
        return Inside("Item2") is var text && text != IntPtr.Zero ? Reason(IL2CPP.Il2CppStringToManaged(text)) : Trouble;

        IntPtr Inside(string name)
        {
            var field = IL2CPP.il2cpp_class_get_field_from_name(IL2CPP.il2cpp_object_get_class(box), name);
            return field != IntPtr.Zero ? IL2CPP.il2cpp_field_get_value_object(field, box) : throw new MissingFieldException($"the answer has no {name}");
        }
    }

    private static string? KeyRefusal(int status) => status == 0 ? null : Reason(OldGame.Static(KeyServer, "MMLNKGBHMHP", status) as string);

    private static string? GoodsRefusal(int status) => status == 0 ? null : Reason(Keeper(GoodsKeeper) is { } keeper
        ? OldGame.Call(keeper, "GetResponseCodeFriendlyMessage", status, Maybe(OldGame.Type(Till + "+CABBDKFODEC")), Maybe(OldGame.Type("GACBLALELBP"))) as string : null);

    // ── Buying ──

    private OldRoomShopItem? Item(string room, OldRoomShopKind kind, string id) => (kind == OldRoomShopKind.Key ? Keys(room) : Consumables(room))?.FirstOrDefault(item => item.Id == id);

    public void Buy(string room, OldRoomShopKind kind, string id, long price, Action<string?> done) => Attempt(done, () =>
    {
        if (kind == OldRoomShopKind.Pack) { BuyPack(room, id, price, done); return; }
        if (Item(room, kind, id) is not { } item) { done(Gone); return; }
        if (item.Price != price) { done(OtherPrice); return; }
        _tokensUntil = 0;
        if (kind == OldRoomShopKind.Key) BuyKey(room, item, done);
        else BuyConsumable(room, item, done);
    });

    private void BuyKey(string room, OldRoomShopItem item, Action<string?> done)
    {
        var keeper = Keeper(KeyKeeper) ?? throw new InvalidOperationException("the game has no keys yet");
        if (item.Currency is not { } currency)
        {
            // It knows the keys of other rooms too, once they were listed.
            var promise = OldGame.Call(keeper, "PurchaseRoomKey", TheGuid(item.Alias), item.Price, null);
            Ask(promise, (_, answer) => Refusal(answer), done, _ => Bought());
            return;
        }
        var id = long.Parse(item.Id);
        Ask(OldGame.Static(Till, "INBGDNMFJBP", id, item.Price, TheGuid(currency)), (answer, _) => KeyRefusal(Whole(OldGame.Call(Key(answer), "OMKACDDIFKH"))), done, answer =>
        {
            // So that the doors here open for it.
            var said = Key(answer);
            Or("telling the room of a key", 0, () =>
            {
                if (OldGame.Call(said, "LEPKBGJHEPI") is { } key) OldGame.Call(keeper, "HandleSuccessfulPurchase", key, Maybe(typeof(long)), 0, null);
                return 0;
            });
            Bought();
        });

        static object Key(OldAnswer answer) => answer.As(OldGame.Type(Till + "+RoomKeyPurchaseWithCurrencyResponseDTO")) is { } it && OldGame.Get(it, "RoomKeyResponse") is { } said ? said : throw new InvalidOperationException("the answer has no key");

        void Bought()
        {
            Paid(room);
            _keys.Again();
            Once(() => Owns(item.Id), done);
        }
    }

    private void BuyConsumable(string room, OldRoomShopItem item, Action<string?> done)
    {
        var at = At(room);
        if (at.Here)
        {
            var keeper = Keeper(GoodsKeeper) ?? throw new InvalidOperationException("the game has no consumables yet");
            Ask(OldGame.Call(keeper, "PurchaseRoomConsumable", TheGuid(item.Id), item.Price, MaybeGuid(item.Currency), null), (_, answer) => Refusal(answer), done, _ => Bought());
            return;
        }
        // The server wants to know which count this adds to, if there is one.
        var mine = Things(at.Id)?.FirstOrDefault(thing => GuidIn(thing, "BHIFFGMGNMB") == item.Id);
        var count = MaybeGuid(mine is null ? null : GuidIn(mine, "EINJIPDGFJB"));
        var (promise, type) = item.Currency is { } currency
            ? (OldGame.Static(Till, "IKOCELPAHNN", TheGuid(item.Id), item.Price, TheGuid(currency), count), "DEILBLCDNEA")
            : (OldGame.Static(Till, "CJGEOCBELDM", TheGuid(item.Id), item.Price, count), "MJKFEHPIDME");
        Ask(promise, (answer, _) => answer.As(OldGame.Type(type)) is { } said && OldGame.Call(said, "HKLIOCOLIBM") is { } result ? GoodsRefusal(Whole(OldGame.Call(result, "OMKACDDIFKH"))) : Trouble, done, _ => Bought());

        void Bought()
        {
            Paid(room);
            Again(ThingsOf(at.Id));
            Once(() =>
            {
                _goods.Again();
                return Item(room, OldRoomShopKind.Consumable, item.Id) is { } now && now.Owned > item.Owned;
            }, done);
        }
    }

    private void BuyPack(string room, string id, long price, Action<string?> done)
    {
        if (Currencies(room)?.FirstOrDefault(c => c.Packs?.Any(p => p.Id == id) == true) is not { } currency) { done(Gone); return; }
        var pack = currency.Packs!.First(p => p.Id == id);
        if (pack.Price != price) { done(OtherPrice); return; }
        Ask(OldGame.Static(Till, "MGFDCDCAIIG", TheGuid(id), pack.Amount, price), null, done, _ =>
        {
            Paid(room);
            Once(() =>
            {
                _money.Again();
                return Currencies(room)?.FirstOrDefault(c => c.Id == currency.Id)?.Balance is { } now && now != currency.Balance;
            }, done);
        });
    }

    private void Paid(string room)
    {
        _tokensUntil = 0;
        Again(BalancesOf(At(room).Id));
        _money.Again();
    }

    public void Use(string room, string id, Action<string?> done) => Attempt(done, () =>
    {
        var used = At(room).Here && Keeper(GoodsKeeper) is { } keeper && OldGame.Call(keeper, "UseConsumable", TheGuid(id)) is true;
        _goods.Again();
        done(used ? null : "This can't be used right now. Try again in a moment.");
    });
}

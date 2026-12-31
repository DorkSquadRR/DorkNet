// What one has bought in the shop of this room, from the game's list model for
// it. The names and pictures are with the room's goods, which its manager
// (RoomConsumablesManager) keeps; that one also uses them up.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldBackpackGame : IOldBackpackData
{
    private const string Manager = "RecRoom.Systems.RoomConsumablesManager", Things = "Things for this room", OldPage = "AGUI.StackedUI.BackpackScreen";
    private const string NoItems = "Your things for this room couldn't be loaded. Check your connection and try again.";
    private const float Patience = 20;
    private const int Starting = 1, Active = 2;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly OldReading<List<OldBackpackItem>> _items = new();
    private readonly OldReading<string[]> _room = new();
    /// <summary>The game's own ids, to hand back.</summary>
    private readonly Dictionary<string, object> _ids = new();
    private bool _asked, _told;

    private OldBackpackGame(OldWatchUi ui) => (_ui, _models) = (ui, new(ui, _ => { }));

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("backpack", ui => new OldBackpackMenu(new OldBackpackGame(ui)));

    private float Now => Plex.Now(_ui);

    /// <summary>For what the page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("backpack: " + what, otherwise, read);

    private static object? Goods() => OldGame.Static(Manager, "get_Instance");

    private string[] Room => _room.Get(Now, () => Or("the room", new[] { "", "" }, () => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG") is { } room
        ? new[] { $"{Convert.ToInt64(OldGame.Plain(OldGame.Call(room, "JDMFAGDAABC")))}", OldGame.Plain(OldGame.Call(room, "PBPGPHMFGHP")) as string ?? "" } : new[] { "", "" }))!;

    public string RoomId => Room[0];
    public string RoomName => Room[1];
    /// <summary>It says so itself if there is nothing for sale.</summary>
    public bool HasShop => RoomId.Length > 0 && OldMenusInGame.Has("room-shop");

    private OldModel Model() => _models.Need(Things, "RRUI.Data.RoomConsumableInventoryItemListModel", _ => { });

    public IReadOnlyList<OldBackpackItem>? Items() => _items.Get(Now, () => Or("the things", null, () =>
    {
        if (!_asked && Goods() is { } goods)
        {
            // It has them since one came into the room; this is for what was bought since.
            _asked = true;
            Or("asking for them", 0, () =>
            {
                OldGame.Call(goods, "RefreshRoomConsumablesForCurrentRoom", false);
                OldGame.Call(goods, "RefreshConsumableInventoryForCurrentRoom", false);
                return 0;
            });
        }
        if (Model().Shown() is not { } shown) return null;
        var items = shown.Select(Describe).Where(i => i.Count > 0 || i.State != OldBackpackState.Ready).ToList();
        if (!_told) Mod.Log.Msg($"[menus] backpack: {items.Count} for this room, after {Model().Age:0.0} s");
        _told = true;
        return items;
    }));

    private OldBackpackItem Describe(object item)
    {
        var id = OldGame.Call(item, "BHIFFGMGNMB")!;
        var key = OldGame.Call(id, "ToString") as string ?? $"{id}";
        _ids[key] = id;
        var what = Or("what a thing is", null, () => Ware(id)) ?? Or("what came with a thing", null, () => OldGame.Get(item, "PDEKFIBNACF") is { } bought ? OldGame.Call(bought, "HCBNIIMGEHJ") : null);
        string Read(string getter) => what is null ? "" : OldGame.Plain(OldGame.Call(what, getter)) as string ?? "";
        var failed = OldGame.Call(item, "MFBJPOCPGFJ") is true;
        return new(key, Read("PBPGPHMFGHP") is { Length: > 0 } name ? name : "Something from this room", Read("MNALFFFBMOP"), Read("LBODOGDPCIG") is { Length: > 0 } picture ? picture : null,
            Convert.ToInt32(OldGame.Call(item, "BBAMNLKOLIE")),
            Convert.ToInt32(OldGame.Call(item, "OMKACDDIFKH")) switch { Starting => OldBackpackState.Starting, Active => OldBackpackState.Active, _ => OldBackpackState.Ready },
            failed && OldGame.Call(item, "PEFMPDMDDMK") is true, OldGame.Call(item, "KHEKPNFLBHJ") is true);
    }

    /// <summary>The goods of the room by their id; the game hands it back
    /// through its second value.</summary>
    private static object? Ware(object id)
    {
        if (Goods() is not { } goods) return null;
        var find = goods.GetType().GetMethod("TryGetCachedConsumableById") ?? throw new MissingMethodException("TryGetCachedConsumableById");
        var with = new object?[] { id, null };
        return find.Invoke(goods, with) is true ? with[1] : null;
    }

    public string? Problem() => _models.Known(Things) is { } model && (model.Failed || !model.Ready && model.Age > Patience) ? NoItems : null;

    public void Reload()
    {
        _models.Forget(Things);
        _asked = false;
        _items.Again();
    }

    public void Close()
    {
        _models.Drop();
        _ids.Clear();
        _asked = false;
        _items.Again();
        _room.Again();
    }

    /// <summary>The old backpack, which has the other tabs, as the game had
    /// it. Its own way to this page leads here again.</summary>
    public void OpenPage(OldBackpackPage page) => Or("the old backpack", 0, () =>
    {
        if (_ui.AnyWatch() is not { } watch) return 0;
        var old = OldMenusInGame.Flow(watch, OldPage);
        // Going back from it should not lead through this page again and again.
        if (OldGame.Call(watch, "IsFlowOnStack", old) is true) OldGame.Call(watch, "PopFlow");
        else OldGame.Call(watch, "PushFlow", old, null);
        OldGame.Call(old, page switch
        {
            OldBackpackPage.Skins => "Button_SetSkinsDisplayMode",
            OldBackpackPage.Food => "Button_SetFoodDisplayMode",
            OldBackpackPage.Other => "Button_SetOtherDisplayMode",
            _ => "Button_SetToolsDisplayMode",
        });
        return 0;
    });

    public void Use(string item, Action<string?> done)
    {
        const string no = "This can't be used right now. Try again in a moment.";
        var used = Or("using something", false, () => _ids.TryGetValue(item, out var id) && Goods() is { } goods && OldGame.Call(goods, "UseConsumable", id) is true);
        _items.Again();
        done(used ? null : no);
    }
}

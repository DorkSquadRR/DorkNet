// What is bought in the old store comes in a gift box, and the box stays until
// it is opened: the server gives the item only then. The game has room for one
// box at a time and clears it away when food is taken out of the backpack or
// the next box comes; the player would have to look for it in the next room.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal static class OldGiftBoxes
{
    private const string Gifts = "FFFIMAGLKEG", Store = "RRUI.Data.StoreItemModel";
    private const double LookSeconds = 1, GoneSeconds = 3; // a box that is being opened is gone for a moment too

    private static readonly List<long> Bought = new();
    private static WatchUi? _ui;
    private static string _room = "";
    private static double _next, _gone;

    /// <summary>Puts the box of a purchase in front of the player.</summary>
    /// <returns>False when the game doesn't want it there.</returns>
    public static bool Bring(object box)
    {
        if (OldGame.Static(Store, "ValidateGiftPackageToSpawn", box, null) is not true) return false;
        if (OldGame.Static(Gifts, "FHCIGHLFCMM") is { } waiting) OldGame.Call(waiting, "Add", box);
        if (Room() is var room && room != _room)
        {
            Bought.Clear();
            _room = room;
        }
        if (Id(box) is { } id) Bought.Add(id);
        (_gone, _read) = (0, 0);
        OldGame.Static(Store, "SpawnGiftPackage", box);
        return true;
    }

    public static void Tick()
    {
        if (Bought.Count == 0 || Environment.TickCount64 / 1000d is var now && now < _next) return;
        _next = now + LookSeconds;
        OldGame.Or("the gift boxes", 0, () => { Look(now); return 0; });
    }

    /// <summary>Whether a box that isn't opened yet has this in it.</summary>
    /// <param name="thing">Something with the same four names as a box: a box, or
    /// what the store sells.</param>
    public static bool Has(object thing)
    {
        if (Environment.TickCount64 / 1000d is var now && now >= _read)
        {
            _read = now + LookSeconds;
            Inside.Clear();
            Inside.UnionWith(OldGame.Items(OldGame.Static(Gifts, "FHCIGHLFCMM")).Select(Contents));
        }
        return Contents(thing) is var what && what != Nothing && Inside.Contains(what);
    }

    private static readonly HashSet<string> Inside = new();
    private static double _read;
    private const string Nothing = "|||";

    // Clothes or a hair dye, food, and which look of which tool.
    private static string Contents(object of) => string.Join("|", new[] { "IMGOJBPKHCP", "EIOIGOKMJAP", "PEGMGEEDDLB", "DDAFLKCOLGH" }.Select(name => OldGame.Call(of, name) as string ?? ""));

    private static void Look(double now)
    {
        // The game brings what is unopened into the next room by itself.
        if (Room() != _room) { Bought.Clear(); return; }
        var waiting = OldGame.Items(OldGame.Static(Gifts, "FHCIGHLFCMM")).Where(b => Id(b) is not null).ToDictionary(b => Id(b)!.Value);
        Bought.RemoveAll(id => !waiting.ContainsKey(id)); // opened
        if (Bought.Count == 0) return;
        if (OldGame.Static("GiftManager", "get_Instance") is not { } manager || OldGame.Get(manager, "ActiveGiftBox") is { } box && Ui().Alive(box))
        {
            _gone = 0;
            return;
        }
        if (_gone == 0) _gone = now;
        if (now < _gone + GoneSeconds) return;
        _gone = 0;
        Mod.Log.Msg($"[menus] store: a gift box again, {Bought.Count} not opened yet");
        OldGame.Static(Store, "SpawnGiftPackage", waiting[Bought[^1]]);
    }

    private static WatchUi Ui() => _ui ??= new(Mod.ResolveType);

    private static long? Id(object box) => OldGame.Maybe(OldGame.Call(box, "GLOINNGDHIG")) is { } id ? Convert.ToInt64(id) : null;

    private static string Room() => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG") is { } room ? $"{OldGame.Plain(OldGame.Call(room, "JDMFAGDAABC"))}" : "";
}

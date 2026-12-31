// What the page For This Room in the backpack needs to know.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>The other tabs; the game's own old page still has them all.</summary>
internal enum OldBackpackPage { Tools, Skins, Food, Other }

internal enum OldBackpackState { Ready, Starting, Active }

/// <summary>Something bought in the shop of this room, to use in it.</summary>
internal sealed record OldBackpackItem(string Id, string Name, string Description, string? Picture, int Count,
    OldBackpackState State = OldBackpackState.Ready, bool Failed = false, bool MayUse = true);

/// <summary>The list is null while it loads; Problem tells why if it never
/// came.</summary>
internal interface IOldBackpackData
{
    /// <summary>The room one is in, without the ^.</summary>
    string RoomId { get; }
    string RoomName { get; }
    bool HasShop { get; }

    IReadOnlyList<OldBackpackItem>? Items();
    string? Problem();
    void Reload();
    /// <summary>The menu isn't on show any more.</summary>
    void Close();

    void OpenPage(OldBackpackPage page);
    /// <summary>Reports the problem in plain words, or null when it worked.</summary>
    void Use(string item, Action<string?> done);
}

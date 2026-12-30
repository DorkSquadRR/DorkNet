// A new player gets the watch at the end of the welcome tour and opens it on the
// list of rooms. While an event is on, every room there asks what can be collected
// in it. The game loads the kinds of things to collect when you enter a real room,
// and the tour is none, so the first question fails and the list stops halfway:
// rooms without a name and "@owner" instead of who made them. Until the kinds are
// loaded there are none.
using System;

namespace DorkNet.ClientMod;

internal static class TourRooms
{
    public const string Holder = "RRUI.Data.RoomModel", Count = "GetUncollectedKeepsakeCountPerCategoryForRoom";
    const string Keepsakes = "PDFJLLECNBE", Kinds = "OACDEAPBOPJ";

    static bool _done;

    public static void TourRooms_Prefix(object __instance)
    {
        if (_done) return;
        _done = true;
        OldGame.Or("what can be collected in a room", false, () =>
        {
            var keepsakes = OldGame.As(OldGame.Get(__instance, "NADFFENCFAG")!, Keepsakes);
            if (OldGame.Get(keepsakes, Kinds) is not null) return false;
            var kinds = keepsakes.GetType().GetProperty(Kinds)!.PropertyType;
            var none = Activator.CreateInstance(OldGame.Type("Il2CppSystem.Collections.Generic.Dictionary`2").MakeGenericType(kinds.GetGenericArguments()))!;
            OldGame.Set(keepsakes, Kinds, Activator.CreateInstance(kinds, Game.Pointer(none)));
            return true;
        });
    }
}

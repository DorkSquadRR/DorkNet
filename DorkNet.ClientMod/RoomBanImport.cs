// "Import Room Bans" lists the rooms whose bans can be copied into this one.
// The game means to leave the current room out, but its filter is the wrong
// way round: it kept only the current room.
namespace DorkNet.ClientMod;

internal static class RoomBanImport
{
    public const string List = "AGUI.StackedUI.Dialog.ImportRoomBansScreen+__c", IsShown = "_ShowScreen_b__4_1";

    public static void RoomBanImport_Postfix(ref bool __result) => __result = !__result;
}

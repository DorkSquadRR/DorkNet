// Rec Room Plus, as the game itself sees it. A member is whoever's membership
// ends later than now; the server sends that date. What members save is one
// percentage for everything paid in tokens, and comes with each storefront.
using System;

namespace DorkNet.ClientMod;

internal static class OldPlus
{
    /// <summary>Whether I'm a member. False until the server has answered.</summary>
    public static bool Member => OldGame.Static("EAIGBBHMIKM", "JDKLOJAKAMC") is { } mine && OldGame.Call(mine, "ONIKEPGMKHJ") is true;

    /// <summary>What members pay less, in percent.</summary>
    public static int Percent => Convert.ToInt32(OldGame.Static("DCFKEFHJAGC", "DNDCPGGEMLM"));

    /// <summary>What I pay for something at this price, rounded as the game does it.</summary>
    public static int Price(int full) => Member ? Convert.ToInt32(OldGame.Static("NPFGGHOCCNN", "MADEJPKCLBE", (long)full, Percent)) : full;
}

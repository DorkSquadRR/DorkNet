namespace DorkNet.Server.Services;

/// <summary>Rec Room Plus. Nobody can pay for it here, so everyone is a member
/// (<c>api/CampusCard/v1/UpdateAndGetSubscription</c>), and members pay less
/// for whatever costs tokens. The client shows that lower price itself, worked
/// out from the percentage a storefront carries, so what is charged has to
/// come from <see cref="PriceFor"/>.</summary>
public static class RecRoomPlus
{
    public const int DiscountPercent = 10;

    /// <summary>Gold (<c>LOMOPBPNFCE</c>: Gold 0, Platinum 1). The new menus only
    /// count a Gold player as a member (<c>PlayerCommerceModel</c>), and nothing
    /// asks for Platinum. Who is no member has an expiry date in the past.</summary>
    public const int MemberLevel = 0;

    private const int Tokens = 2;

    /// <summary>What a member pays for something at this price, rounded down
    /// as the client does it (<c>NPFGGHOCCNN.MADEJPKCLBE</c>).</summary>
    public static long PriceFor(long price, int currencyType) =>
        currencyType == Tokens ? Math.Max(0, price * (100 - DiscountPercent) / 100) : price;
}

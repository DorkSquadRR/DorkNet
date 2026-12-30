using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>
/// The "New Player" challenges. The game brings their texts, help pictures and
/// families along (<c>RecRoom.NewPlayerChallenges.NewPlayerChallengesConfig</c>)
/// and only shows an objective it has a text for; the server says which ones
/// there are and in what order.
///
/// The challenges of a family come one after the other, so none may ask for
/// something a new player can't do: the skin and the film two of them need are
/// what the one before gives. The last one of a family shows a picture of its
/// reward (<c>Rewards_Glove</c>, <c>Rewards_Hair</c> and so on), and the box has
/// something of that kind in it.
/// </summary>
public static class NewPlayerChallengeCatalog
{
    public const int Tokens = 25, Xp = 25;

    /// <param name="Order">The game sorts by it and reports it when the
    /// challenge is done. Kept per player, so it must stay the same.</param>
    /// <param name="Objective">The game's <c>ObjectiveType</c>.</param>
    /// <param name="Reward">What is in the box; tokens when there is none.</param>
    public sealed record Challenge(int Order, int Objective, Func<StoreItemEntity, bool>? Reward = null);

    public static readonly IReadOnlyList<Challenge> All =
    [
        // Dorm Room Basics
        new(100, 41 /* DrinkWater */),
        new(101, 42 /* ColorOnWhiteboard */, i => i.Slug.StartsWith("equipment-skin:[Basketball]:", StringComparison.Ordinal)),
        new(102, 43 /* SetBasketballSkin */),
        new(103, 44 /* ThrowBasketball */, Clothes("wrist")),
        // Outfit
        new(200, 38 /* SaveOutfitSlot */),
        new(201, 47 /* ToggleOwnedClothes */),
        new(202, 48 /* EquipHat */),
        new(203, 50 /* SaveNewOutfitSlot */),
        new(204, 49 /* LoadOutfit */, Clothes("hair")),
        // Social
        new(300, 30 /* GoToRecCenter */),
        new(301, 57 /* SpawnFoodWithOtherPlayers */),
        new(302, 58 /* EmoteInRecCenter */),
        new(303, 59 /* SendRoomChatInRecCenter */),
        new(304, 6 /* CheerAPlayer */),
        new(305, 2 /* AddAFriend */),
        new(306, 60 /* UseFrendotron */),
        new(307, 61 /* GoToDormRoom */, Clothes("torso")),
        // Explore. "Check out ^InkInc" (62) is left out: that room is gone.
        new(400, 63 /* VisitPublicRRO */),
        new(401, 32 /* VisitACustomRoom */),
        new(402, 64 /* VisitPublicRoomBySource */),
        new(403, 8 /* CheerARoom */),
        new(404, 65 /* FavoriteARoom */),
        new(405, 9 /* SubscribeToPlayer */),
        new(406, 3 /* PartyUp */, Clothes("accessory")),
        // Camera
        new(500, 51 /* SpawnCamera */),
        new(501, 52 /* TakeSelfie */),
        new(502, 53 /* PrintSelfie */),
        new(503, 54 /* TakePictureOfPlayer */),
        new(504, 55 /* PrintPictureOfPlayer */),
        new(505, 56 /* PublishSelfieWithPlayer */, i => i.Slug == "consumable-camerafilterconsumable-bw"),
        new(506, 66 /* TakePhotoWithFilter */, i => i.Slug.StartsWith("equipment-skin:[ShareCamera]:", StringComparison.Ordinal)),
        // Player Profile
        new(600, 67 /* OpenYourPlayerProfile */),
        new(601, 68 /* OpenOnlineStatusModal */),
        new(602, 69 /* ChangeProfilePicture */),
        new(603, 70 /* ChangePlayerDisplayName */),
        new(604, 71 /* ChangePlayerDescriptionText */),
        new(605, 72 /* OpenPlayerPronounsModal */),
        new(606, 73 /* OpenOtherPlayersProfile */),
        new(607, 75 /* FavoriteAFriend */, Clothes("head")),
    ];

    /// <summary>The first five DorkNet had, by the numbers players finished
    /// them under.</summary>
    private static readonly int[] Before = [200, 401, 305, 300, 304];

    /// <summary>Null when there is no such challenge.</summary>
    public static Challenge? Find(int order) =>
        All.FirstOrDefault(c => c.Order == (order >= 0 && order < Before.Length ? Before[order] : order));

    private static Func<StoreItemEntity, bool> Clothes(string category) =>
        i => i.Category == category && i.Price <= 2000 && i.Slug.StartsWith("wardrobe-", StringComparison.Ordinal);
}

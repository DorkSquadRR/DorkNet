namespace DorkNet.Server.Controllers.Match;

/// <summary>Why a player can't go somewhere, as the 2023-03-21 client numbers
/// it (RecNet.Matchmaking, sent as <c>errorCode</c>). Each number has its own
/// text in the game, so the right one matters: 4 is "event not started", not
/// "no such room".</summary>
public enum MatchmakingError
{
    UnknownError = -1,
    Success = 0,
    NoSuchGame = 1,
    PlayerNotOnline = 2,
    InsufficientSpace = 3,
    EventNotStarted = 4,
    EventAlreadyFinished = 5,
    BlockedFromRoom = 7,
    JuniorNotAllowed = 11,
    Banned = 12,
    AlreadyInBestInstance = 13,
    InsufficientRelationship = 14,
    UpdateRequired = 16,
    AlreadyInTargetInstance = 17,
    UGCNotAllowed = 19,
    NoSuchRoom = 20,
    RoomIsNotActive = 22,
    RoomBlockedByCreator = 23,
    RoomIsPrivate = 25,
    RoomInstanceIsPrivate = 26,
    DeviceClassNotSupported = 30,
    DeviceClassNotSupportedByRoomOwner = 31,
    MovementModeNotSupportedByRoomOwner = 32,
    EventIsPrivate = 35,
    EventIsFull = 36,
    RoomInviteExpired = 40,
    NoAvailableRegion = 45,
    NotorietyTooPoor = 50,
    BannedFromRoom = 55,
    NoSuchClub = 70,
    ClubHasNoClubhouse = 71,
    ClubIsNotActive = 73,
    NotAMemberOfClub = 74,
    BannedFromClub = 75,
    InstanceJoinNotPermitted = 76,
    LevelTooLow = 77,
    ChatPartyInviteNotFound = 78,
    ChatPartyInviteModerated = 79,
    ChatMessageNotAnInvite = 80,
}

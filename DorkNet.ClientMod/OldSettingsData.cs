// What the settings page needs from the game.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>Every setting there is a number for: 0 or 1 for a switch, the
/// place in the row of names for a choice, 0 to 1 for a volume.</summary>
internal enum OldSettingsKey
{
    None,
    // Audio
    Music, Sounds, Ambience, Voices, VoicesICanHear, VoicePitch, Microphone, SystemMicrophone, MuteGesture, Videos,
    // Experience
    PersonalSpace, IgnoreBubble, AppearOnlineTo, HeadBob, FriendsComeOnline, IComeOnline, TapToOpenWatch, WatchNotifications,
    NoGiftNotifications, AvoidJuniors, NoBubblesForFriends, FullBody, WatchSize, OutsideScrollbars, WatchScrollbarSide, ToolScrollbarSide,
    TouchGrid, FadeCursor, QuickClicks, TutorialSubtitles, Theme, LoginScreen, MakerPenMenus,
    // Watch notifications
    FriendRequests, FriendOnline, Cheers, Rooms, Invites, Subscriptions, Events, Clubs, CreatorFeedback, RoomNotifications,
    // Gameplay
    Seated, Walking, WalkingHand, SwipeMode, ThumbstickWalk, AutoSprint, SwipeRotate, MotionTurn, Strafe, RoomCenter, TouchToTeleport,
    NaturalGrip, StabilizeHands, ThumbstickScrolling, GripTurning, VehicleInput, InteractLabels, LegacyFlying, EmoteHand,
    Sensitivity, SensitivityAcross, SensitivityUp, InvertUp, InvertAcross, AutoFire, MotionControls, FaceTracking, ArWalking, ArHost,
    HideHints, SeatRecentering, SprintInput, LookAcceleration, ThirdPerson, HandButtons,
    // Comfort
    ComfortFly, ComfortClimb, ComfortRotate, ComfortWalk, ComfortSprint, ComfortVehicle, ComfortTeleport, ComfortFall, ComfortForces,
    ComfortMode, ComfortTechnique, ComfortSize, Vignette,
    // Advanced
    Graphics, StreamingCam, BackupMinutes, ShowNames, ShowVoiceLines, OnlyMyNetwork, ShareCamGesture, ModeratorDisplay, VSync, OwnName,
    // Picked from a list of their own
    Language, ControlScheme,
}

/// <summary>What a button on the page has the game do.</summary>
internal enum OldSettingsAct
{
    AllowMicrophone, JuniorHelp, RecalibrateRoom, RecalibrateArFloor, StreamMixer, HelpPage, RestorePurchases, ControllerHelp, Diagnostics, SendGameLog,
    /// <summary>The game's own settings page, for what only that has.</summary>
    GamesOwnPage,
    /// <summary>The settings a new player gets to see are done.</summary>
    CloseFirstSettings,
}

internal enum OldSettingsInput { Gamepad, Mouse, Touch }

/// <summary>Who plays and on what: it decides which settings there are.</summary>
[Flags]
internal enum OldSettingsHas
{
    None = 0,
    Vr = 1 << 0,
    Junior = 1 << 1,
    Moderator = 1 << 2,
    PlayStation = 1 << 3,
    Xbox = 1 << 4,
    Ios = 1 << 5,
    Android = 1 << 6,
    /// <summary>A headset with a trackpad.</summary>
    Trackpad = 1 << 7,
    /// <summary>A headset whose sticks can be used to walk and scroll.</summary>
    Thumbsticks = 1 << 8,
    NaturalGrip = 1 << 9,
    Strafe = 1 << 10,
    RoomCalibration = 1 << 11,
    SystemMicrophone = 1 << 12,
    StreamingCam = 1 << 13,
    Ar = 1 << 14,
    /// <summary>The quality of the graphics can be picked.</summary>
    Graphics = 1 << 15,
    ControlSchemes = 1 << 16,
    ThirdPerson = 1 << 17,
    FullBody = 1 << 18,
    Languages = 1 << 19,
    OtherDevices = 1 << 20,
    Purchases = 1 << 21,
    GameLog = 1 << 22,
    /// <summary>The room lets one pick between walking and teleporting.</summary>
    PicksMovement = 1 << 23,
    /// <summary>The room sets how loud voices are.</summary>
    VoicesSetByRoom = 1 << 24,
    /// <summary>The mod can set how loud videos are.</summary>
    Videos = 1 << 25,
    /// <summary>The mod's themes are ready.</summary>
    Themes = 1 << 26,
    /// <summary>The game has A/B tests to change.</summary>
    Tests = 1 << 27,
    /// <summary>One's height can be measured.</summary>
    Height = 1 << 28,
}

/// <summary>Why someone can't talk; the worst one counts.</summary>
internal enum OldSettingsVoice { Fine, NoPermission, MutedByRole, AccountRestricted, Banned }

/// <summary>A button of the controller, or a key, and what it does.</summary>
internal readonly record struct OldSettingsBinding(string Button, string Does, OldSettingsSide Side = OldSettingsSide.Left);
internal enum OldSettingsSide { Left, Right, Above, Below }

/// <param name="Title">Such as "Gamepad Controls". For a headset without
/// a picture there are no bindings: the game's own page has them.</param>
/// <param name="Picture">The game's own picture of the controller, if it has one.</param>
internal sealed record OldSettingsControls(string Title, string? Picture, IReadOnlyList<OldSettingsBinding> Bindings);

internal enum OldSettingsStage { Before, Measuring, After }
/// <param name="Progress">0 to 1 while measuring.</param>
/// <param name="Says">The height in words; empty if it was never measured.</param>
internal readonly record struct OldSettingsHeight(OldSettingsStage Stage, float Progress, string Says);

/// <summary>Which watch one's own values of the tests make: a mix if one
/// changed some of them alone.</summary>
internal enum OldSettingsWatch { Default, Old, New, Mixed }

/// <summary>One setting of an A/B test.</summary>
/// <param name="Id">Its test and its own name, in whatever form.</param>
/// <param name="Area">The group it's in, such as "Store and avatar".</param>
/// <param name="Title">The test's name for people.</param>
/// <param name="Note">What to know about the test; mostly empty.</param>
/// <param name="Name">The setting's name for people.</param>
/// <param name="Options">What it can be. Empty for a number.</param>
internal sealed record OldSettingsTest(string Id, string Area, string Title, string Note, string Name, IReadOnlyList<(string Value, string Name)> Options);

/// <param name="Own">The player's own value; null if they have none.</param>
/// <param name="Otherwise">What it is without, in words.</param>
/// <param name="FromServer">That's the server's choice, not the game's.</param>
internal readonly record struct OldSettingsTestValue(string? Own, string Otherwise, bool FromServer);

/// <summary>What the page needs from the game. The stand-in has its own.
/// <c>say</c> takes a line for the player: what went wrong, or what else to
/// know. It isn't called when there is nothing to tell.</summary>
internal interface IOldSettingsData
{
    OldSettingsHas Has { get; }
    OldSettingsInput Input { get; }
    OldSettingsVoice Voice { get; }
    /// <summary>How loud the microphone is right now, 0 to 1.</summary>
    float Loudness { get; }
    /// <summary>What the graphics can be set to on this device.</summary>
    IReadOnlyList<string> GraphicsNames { get; }

    /// <summary>NaN while it's still on its way from the server.</summary>
    float Get(OldSettingsKey setting);
    /// <summary>Saves it: for a slider only once the player lets go.</summary>
    void Set(OldSettingsKey setting, float value, Action<string> say);
    void Do(OldSettingsAct act, Action<string> say);

    /// <summary>For Language and ControlScheme. Null while loading.</summary>
    IReadOnlyList<(string Id, string Name)>? Choices(OldSettingsKey setting);
    string Picked(OldSettingsKey setting);
    void Pick(OldSettingsKey setting, string id, Action<string> say);

    /// <summary>Null while the controls aren't known.</summary>
    OldSettingsControls? Controls { get; }

    OldSettingsHeight Height { get; }
    void MeasureHeight();
    /// <summary>Saves what was measured.</summary>
    void KeepHeight();
    /// <summary>Stops measuring, or forgets what wasn't kept.</summary>
    void LeaveHeight();

    /// <summary>What a phone may be sent. Null while loading;
    /// <paramref name="problem"/> tells why there is nothing.</summary>
    IReadOnlyList<(string Name, bool On)>? PhoneNotifications(out string? problem);
    void SetPhoneNotification(int which, bool on, Action<string> say);
    void LoadPhoneNotifications();

    /// <summary>Lets another device sign in; it shows the code.
    /// <paramref name="done"/> gets the problem, or null.</summary>
    void AuthorizeDevice(string code, Action<string?> done);

    /// <summary>The settings of the A/B tests a player may change, those of
    /// one test together, those of one area too.</summary>
    IReadOnlyList<OldSettingsTest> Tests { get; }
    /// <summary>Asked for every one, ten times a second: don't read the
    /// server's answer anew each time.</summary>
    OldSettingsTestValue TestValue(OldSettingsTest test);
    /// <summary>Whether the player has a value of their own there. Asked for
    /// all of them at once.</summary>
    bool IsOwn(OldSettingsTest test);
    /// <summary>Null goes back to the default.</summary>
    void SetTest(OldSettingsTest test, string? value, Action<string> say);
    /// <summary>A number, one step up (1) or down (-1).</summary>
    void StepTest(OldSettingsTest test, int by, Action<string> say);
    void ResetTests(Action<string> say);
    /// <summary>False if the game couldn't get them, so nothing has an effect.</summary>
    bool TestsRun { get; }
    /// <summary>The values are others than the game started with.</summary>
    bool TestsWantRestart { get; }
    OldSettingsWatch Watch { get; }
    void PickWatch(OldSettingsWatch watch, Action<string> say);

    /// <summary>The page is no longer on show.</summary>
    void Close();
}

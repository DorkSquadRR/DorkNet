// All settings, one line each: what they are called, where they are, who sees
// them. The page is drawn from this.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal enum OldSettingsKind
{
    Switch,
    /// <summary>A slider that stops at names.</summary>
    Stops,
    /// <summary>A slider from none to all.</summary>
    Level,
    /// <summary>A number with less and more.</summary>
    Number,
    /// <summary>Leads to a view of its own.</summary>
    Link,
    Act,
    /// <summary>Only words.</summary>
    Text,
}

internal sealed record OldSetting(string Tab, OldSettingsKind Kind, string Name, OldSettingsKey Key = OldSettingsKey.None, string About = "")
{
    /// <summary>The game's names for the values, from 0; for a Level,
    /// those of its two ends.</summary>
    public string[] Names { get; init; } = Array.Empty<string>();
    /// <summary>What the names stand for, where it isn't 0, 1, 2.</summary>
    public float[]? Values { get; init; }
    public OldSettingsAct Act { get; init; }
    /// <summary>The view a Link leads to.</summary>
    public string View { get; init; } = "";
    public Func<IOldSettingsData, bool> When { get; init; } = _ => true;
    /// <summary>Why it can't be changed right now; empty if it can.</summary>
    public Func<IOldSettingsData, string> Locked { get; init; } = _ => "";
    /// <summary>A second line on a button.</summary>
    public Func<IOldSettingsData, string> Detail { get; init; } = _ => "";
    /// <summary>Asked before it's switched on.</summary>
    public string Ask { get; init; } = "";
    /// <summary>Its explanation where other buttons do it.</summary>
    public string PlayStationAbout { get; init; } = "";
    /// <summary>A button that shares its place.</summary>
    public OldSetting? Beside { get; init; }
    /// <summary>Sixths of the page's width.</summary>
    public int Width { get; init; }
    /// <summary>Wasn't on the page of 2022.</summary>
    public bool Later { get; init; }
    /// <summary>Was on it, but this client can't do it anymore.</summary>
    public bool Gone { get; init; }

    public string Id => Key != OldSettingsKey.None ? Key.ToString() : Name;
}

internal static class OldSettingsTable
{
    public const string Help = "help", Audio = "audio", Experience = "experience", Gameplay = "gameplay", Advanced = "advanced",
        Watch = "watch", Comfort = "comfort", ComfortMode = "comfort-mode", Tests = "tests";

    private const OldSettingsKind Switch = OldSettingsKind.Switch, Stops = OldSettingsKind.Stops, Level = OldSettingsKind.Level,
        Number = OldSettingsKind.Number, Link = OldSettingsKind.Link, Act = OldSettingsKind.Act, Text = OldSettingsKind.Text;

    private static Func<IOldSettingsData, bool> If(OldSettingsHas has) => d => (d.Has & has) != 0;
    private static bool Is(IOldSettingsData d, OldSettingsHas has) => (d.Has & has) != 0;
    private static bool On(IOldSettingsData d, OldSettingsKey key) => d.Get(key) > 0.5f;
    private static Func<IOldSettingsData, bool> Uses(params OldSettingsInput[] inputs) => d => !Is(d, OldSettingsHas.Vr) && inputs.Contains(d.Input);

    private static readonly Func<IOldSettingsData, bool> Vr = If(OldSettingsHas.Vr), Screen = d => !Is(d, OldSettingsHas.Vr),
        Grown = d => !Is(d, OldSettingsHas.Junior), Ar = If(OldSettingsHas.Ar),
        Mouse = Uses(OldSettingsInput.Mouse), Gamepad = Uses(OldSettingsInput.Gamepad), Touch = Uses(OldSettingsInput.Touch),
        Buttons = Uses(OldSettingsInput.Mouse, OldSettingsInput.Gamepad), Sticks = Uses(OldSettingsInput.Gamepad, OldSettingsInput.Touch);
    private static readonly Func<IOldSettingsData, string>
        ByRoom = d => Is(d, OldSettingsHas.PicksMovement) ? "" : "The room you are in doesn't let you change this.",
        NoVignette = d => On(d, OldSettingsKey.Vignette) ? "" : "Vignette is off.",
        NoVoice = d => d.Voice is OldSettingsVoice.Fine or OldSettingsVoice.NoPermission ? "" : "You can't use voice chat right now.";

    private static readonly string[] Vignettes = { "Off", "Partial", "Full Screen" };
    private static readonly string[] Sides = { "Left", "Adaptive", "Right" };
    private const string SwipeText = "Enable/Disable rotating your view by swiping left/right on the trackpad or analog stick.";
    private const string GripPlayStation = "Enable rotation by holding down the left controller's \"X\" button and the right controller's \"O\" button while performing a \"steering\" motion with both hands. Grip turning cannot be used while in the Seated VR Mode.";
    private const string GripText = "Enable rotation by holding down both thumbsticks while performing a \"steering\" motion with both hands. Grip turning cannot be used while in the Seated VR Mode.";

    public static readonly IReadOnlyList<OldSetting> All = new OldSetting[]
    {
        // ── Audio ──
        new(Audio, Level, "Music", OldSettingsKey.Music, "Volume of in-game music."),
        new(Audio, Level, "Sounds", OldSettingsKey.Sounds, "Volume of in-game sound effects."),
        new(Audio, Level, "Ambience", OldSettingsKey.Ambience, "Volume of background audio (e.g., birds chirping)."),
        new(Audio, Level, "Voices", OldSettingsKey.Voices, "Volume of other players' voices.")
            { When = Grown, Locked = d => Is(d, OldSettingsHas.VoicesSetByRoom) ? "This room sets the volume right now." : "" },
        new(Audio, Stops, "Voices I can hear", OldSettingsKey.VoicesICanHear, "You will hear players in all categories to the left of the slider. Note, players outside the selected group will still be able to hear you even if you can't hear them.")
            { When = Grown, Names = new[] { "None", "Party", "Faves", "Friends", "All" } },
        new(Audio, Stops, "My voice pitch", OldSettingsKey.VoicePitch, "Raise or lower the pitch of your voice when speaking through the microphone.")
            { When = Grown, Names = new[] { "Lower", "Normal", "Higher" } },
        new(Audio, Stops, "My microphone", OldSettingsKey.Microphone, "Turn your microphone On, Off, or to Push to Talk (PTT).")
            { When = Grown, Names = new[] { "Off", "PTT", "On" }, Locked = NoVoice },
        new(Audio, Switch, "Use system microphone", OldSettingsKey.SystemMicrophone, "Use the default microphone for your OS.")
            { When = d => Grown(d) && Is(d, OldSettingsHas.SystemMicrophone) },
        // Ours, like every one of DorkNet's own below.
        new(Audio, Level, "Videos", OldSettingsKey.Videos, "Volume of Remote Video Players, for you alone.") { When = If(OldSettingsHas.Videos), Later = true },
        new("audio-foot", Switch, "Mute Gesture", OldSettingsKey.MuteGesture, "Enable/Disable muting your microphone by placing your hand in front of your mouth. This is only effective when your microphone is set to On.")
            { When = d => Vr(d) && Grown(d), Locked = d => d.Get(OldSettingsKey.Microphone) >= 2 ? "" : "Needs your microphone to be On." },

        // ── Experience ──
        new(Experience, Stops, "Personal Space", OldSettingsKey.PersonalSpace, "Determines how close other players can get to you. The smaller this is, the closer they can teleport to you.")
            { When = Vr, Names = new[] { "Small", "Med", "Large" } },
        new(Experience, Stops, "Ignore Bubble", OldSettingsKey.IgnoreBubble, "Determines how close other players have to be to start fading out. This setting cannot be changed if you are on a Junior Account.")
            { Names = new[] { "Off", "Small", "Med", "Large" }, Locked = d => Is(d, OldSettingsHas.Junior) ? "This setting cannot be changed on a Junior Account." : "" },
        new(Experience, Stops, "Appear Online To:", OldSettingsKey.AppearOnlineTo, "Determines who can see when you are online.")
            { Names = new[] { "All", "Friends", "Favorites", "No One" } },
        new(Experience, Link, "Watch Notification Preferences") { View = "watch" },
        new(Experience, Link, "Mobile Notification Preferences") { View = "phone", When = If(OldSettingsHas.Ios | OldSettingsHas.Android) },
        new(Experience, Level, "Head Bob Amount", OldSettingsKey.HeadBob, "How much the camera moves with your head.") { When = Screen, Names = new[] { "Off", "Max" } },
        new(Experience, Switch, "Notify me when friends come online", OldSettingsKey.FriendsComeOnline),
        new(Experience, Switch, "Notify friends when I come online", OldSettingsKey.IComeOnline),
        new(Experience, Switch, "Tap watch to open menu", OldSettingsKey.TapToOpenWatch, "While active, you'll have to tap your watch to open the menu.") { When = Vr },
        new(Experience, Switch, "Enable watch notifications", OldSettingsKey.WatchNotifications, "Enable/Disable watch vibration and visual notifications."),
        new(Experience, Switch, "Disable gift notifications", OldSettingsKey.NoGiftNotifications, "Gifts won't pop up but you will still receive them."),
        new(Experience, Switch, "Try to matchmake me with non-Junior players", OldSettingsKey.AvoidJuniors, "Prefer non-Junior players when matchmaking.") { When = Grown },
        new(Experience, Switch, "Don't apply space bubbles to friends", OldSettingsKey.NoBubblesForFriends, "Friends will ignore your personal space and ignore bubble."),
        new(Experience, Switch, "Use New Home Screen") { Gone = true },
        new(Experience, Stops, "Theme") { Gone = true, Names = new[] { "Light", "Dark" } },
        // Ours, in the place of the one the game dropped.
        new(Experience, Stops, "Theme", OldSettingsKey.Theme, "The colors of the new menus, wherever you still see one. The old watch keeps its own.")
            { When = If(OldSettingsHas.Themes), Names = new[] { "Light", "Dark", "DorkNet", "DorkNet Light" }, Later = true },
        new(Experience, Stops, "Login screen", OldSettingsKey.LoginScreen, "What you see before you log in, from the next time on. The old one is a 3D room.")
            { When = d => Screen(d) && OldLogin.CanPick, Names = new[] { "New", "Old" }, Later = true },
        new(Experience, Stops, "Maker Pen menus", OldSettingsKey.MakerPenMenus, "The small menu on the Maker Pen and the palette it opens. The old ones are from 2022.")
            { When = _ => OldPen.CanPick, Names = new[] { "New", "Old" }, Later = true },
        new(Experience, Link, "Language", OldSettingsKey.Language, "This setting is device-specific.")
            { View = "pick:Language", When = If(OldSettingsHas.Languages), Detail = d => NameOf(d, OldSettingsKey.Language), Later = true },
        new(Experience, Switch, "Tutorial subtitles", OldSettingsKey.TutorialSubtitles, "Enable/Disable subtitles for tutorial voice over.") { When = Vr, Later = true },
        new(Experience, Switch, "Use Full Body (Beta Feature)", OldSettingsKey.FullBody) { When = If(OldSettingsHas.FullBody), Later = true },
        new(Experience, Stops, "Watch Menu Size", OldSettingsKey.WatchSize, "Change the size of your Watch Menu in VR. Note: this does not affect the menu size on screen mode.")
            { When = Vr, Names = new[] { "Small", "Large" }, Later = true },
        new(Experience, Switch, "Exterior scrollbars", OldSettingsKey.OutsideScrollbars, "Moves most scrollbars outside the watch, and exposes paging buttons to quickly scroll up and down.") { When = Vr, Later = true },
        new(Experience, Stops, "Watch scrollbar side", OldSettingsKey.WatchScrollbarSide, "The side of the exterior scrollbars while using the watch. Adaptive: on the side opposite to the hand that has the watch open. Some windows will not respect the preferred side, such as chat.")
            { When = Vr, Names = Sides, Later = true },
        new(Experience, Stops, "Tool scrollbar side", OldSettingsKey.ToolScrollbarSide, "The side of the exterior scrollbars while interacting with tools: Maker Pen, Share Cam, etc. Adaptive: on the side opposite to the hand holding the tool. Some windows will not respect the preferred side, such as chat.")
            { When = Vr, Names = Sides, Later = true },
        new(Experience, Switch, "Touch UI grid", OldSettingsKey.TouchGrid, "Enables a grid that shows up when your hand is close enough to a menu to physically touch it.") { When = Vr, Later = true },
        new(Experience, Switch, "Fade UI cursor", OldSettingsKey.FadeCursor, "Fades the laser and cursor as your hand gets closer to a menu, and hides the cursor when your hand is close enough to touch it. You will still have a cursor when using the laser pointer.") { When = Vr, Later = true },
        new(Experience, Switch, "Quicker clicks", OldSettingsKey.QuickClicks, "You click a button as soon as your hand leaves it, instead of having to pull your hand away from the menu. You can then no longer cancel a press by moving your hand far enough away.") { When = Vr, Later = true },

        // ── Watch notifications ──
        new(Watch, Switch, "Friend Requests", OldSettingsKey.FriendRequests),
        new(Watch, Switch, "Friend Online Status", OldSettingsKey.FriendOnline, "Updates when friends appear online."),
        new(Watch, Switch, "Cheers", OldSettingsKey.Cheers, "Cheers from other players."),
        new(Watch, Switch, "Rooms", OldSettingsKey.Rooms, "Co-Owner invites and removals."),
        new(Watch, Switch, "Invites", OldSettingsKey.Invites, "Invites to games and parties."),
        new(Watch, Switch, "Subscriptions", OldSettingsKey.Subscriptions, "Updates from players you're subscribed to."),
        new(Watch, Switch, "Events", OldSettingsKey.Events, "Player created events."),
        new(Watch, Switch, "Clubs", OldSettingsKey.Clubs, "Club updates and requests."),
        new(Watch, Switch, "Creator Feedback", OldSettingsKey.CreatorFeedback, "Feedback about your creations."),
        new(Watch, Switch, "Room Notifications", OldSettingsKey.RoomNotifications, "Player created Room Notifications."),

        // ── Gameplay, in VR ──
        new(Gameplay, Stops, "VR mode", OldSettingsKey.Seated, "Seated VR lets you appear standing even when you're sitting down. Grip turning cannot be used while in the Seated VR Mode.")
            { When = Vr, Names = new[] { "Standing", "Seated" } },
        new(Gameplay, Stops, "Movement mode", OldSettingsKey.Walking, "Whether you move by teleporting or walking. Most players choose Walk. Try Teleport if you experience motion discomfort.")
            { When = Vr, Names = new[] { "Teleport", "Walk" }, Locked = ByRoom },
        new(Gameplay, Stops, "Walking hand", OldSettingsKey.WalkingHand, "Which controller is used for walking.") { When = Vr, Names = new[] { "Left Hand", "Right Hand" } },
        new(Gameplay, Link, "Measure Height", About: "Measures how tall you are, so that items and costumes fit you in VR.") { When = If(OldSettingsHas.Height), View = "height", Detail = d => d.Height.Says },
        new(Gameplay, Link, "Comfort options...", About: "Comfort Mode, and when the edges of your view go dark, to help combat motion sickness.") { When = Vr, View = "comfort" },
        new(Gameplay, Stops, "Swipe rotate mode", OldSettingsKey.SwipeMode, "Whether Swipe Rotate turns you in steps of 45 or 90 degrees, or smoothly. Most players use Snap at first. Try Smooth if you are already comfortable in VR.")
            { When = Vr, Names = new[] { "Snap 45", "Snap 90", "Smooth" }, Locked = d => On(d, OldSettingsKey.SwipeRotate) ? "" : "Swipe rotate is off." },
        new(Gameplay, Stops, "Thumbstick Walk mode", OldSettingsKey.ThumbstickWalk, "Determines if the input direction is relative to your head or controller.")
            { When = If(OldSettingsHas.Thumbsticks), Names = new[] { "Off", "Head", "Hand" } },
        new(Gameplay, Act, "Recalibrate roomscale", About: "Recalibrate room center, height, and play area.") { When = If(OldSettingsHas.RoomCalibration), Act = OldSettingsAct.RecalibrateRoom },
        new(Gameplay, Switch, "Auto sprint", OldSettingsKey.AutoSprint, "Automatically sprint by pushing the walk stick all the way forward.") { When = Vr },
        new(Gameplay, Switch, "Swipe rotate", OldSettingsKey.SwipeRotate, SwipeText) { When = Vr, PlayStationAbout = "Enable/Disable rotating your view by pressing the X or O buttons." },
        new(Gameplay, Switch, "Motion turn", OldSettingsKey.MotionTurn, "Turn on the animation and vignette for swipe turns, or off to make them instantaneous.") { When = Vr },
        new(Gameplay, Switch, "Strafe", OldSettingsKey.Strafe, "Walk sideways using X and O on the walking hand.") { When = If(OldSettingsHas.Strafe) },
        new(Gameplay, Switch, "Show room center", OldSettingsKey.RoomCenter, "Display a marker indicating the center and front direction of your play area in-game.") { When = Vr },
        new(Gameplay, Switch, "Touch to teleport (Vive)", OldSettingsKey.TouchToTeleport, "Touch the trackpad instead of clicking on it to teleport.") { When = If(OldSettingsHas.Trackpad) },
        new(Gameplay, Switch, "Don't lock tools in hand (Index, Oculus)", OldSettingsKey.NaturalGrip, "Hold and release objects using grip controls. When off, certain objects lock to your hand and require manually dropping.") { When = If(OldSettingsHas.NaturalGrip) },
        new(Gameplay, Switch, "Stabilize hands", OldSettingsKey.StabilizeHands, "Remove small movements from your hands.") { When = Vr },
        new(Gameplay, Switch, "Thumbstick Scrolling", OldSettingsKey.ThumbstickScrolling, "Use the controller to scroll while aiming at a menu.") { When = If(OldSettingsHas.Thumbsticks) },
        new(Gameplay, Stops, "Grip turning mode", OldSettingsKey.GripTurning, GripText)
            { When = Vr, Names = new[] { "Off", "Smooth", "Step" }, PlayStationAbout = GripPlayStation, Locked = d => On(d, OldSettingsKey.Seated) ? "Cannot be used while in the Seated VR Mode." : "" },
        new(Gameplay, Stops, "Vehicle Input Method", OldSettingsKey.VehicleInput, "Whether you will use motion or button input to control vehicles.") { When = If(OldSettingsHas.Thumbsticks), Names = new[] { "Motion", "Button" } },
        new(Gameplay, Switch, "Show Interact Labels", OldSettingsKey.InteractLabels, "Display helpful UI labels near your hand to communicate what kind of interactions you can perform.") { When = Vr },
        new(Gameplay, Switch, "Legacy Flying", OldSettingsKey.LegacyFlying, "Fly with either hand by aiming up and holding the Teleport button.") { When = Vr },
        new(Gameplay, Stops, "Emote wheel hand", OldSettingsKey.EmoteHand, "Selects which hand opens the emote menu. The other hand will be able to open the watch menu, accept notifications, and quickly open other players' profiles.")
            { When = Vr, Names = new[] { "Left", "Right", "Both" }, Later = true },

        // ── Gameplay, on a screen ──
        new(Gameplay, Number, "Mouse Look Sensitivity", OldSettingsKey.Sensitivity, "Mouse sensitivity (speed).") { When = Mouse, Width = 3 },
        new(Gameplay, Number, "Horizontal Look Sensitivity", OldSettingsKey.SensitivityAcross, "Camera sensitivity (speed).") { When = Sticks, Width = 3 },
        new(Gameplay, Number, "Vertical Look Sensitivity", OldSettingsKey.SensitivityUp, "Camera sensitivity (speed).") { When = Sticks, Width = 3 },
        new(Gameplay, Switch, "Invert Mouse Vertical", OldSettingsKey.InvertUp, "Invert the Y-axis for camera movement.") { When = Mouse },
        new(Gameplay, Switch, "Invert Mouse Horizontal", OldSettingsKey.InvertAcross, "Invert the X-axis for camera movement.") { When = Mouse },
        new(Gameplay, Switch, "Invert Look Vertical", OldSettingsKey.InvertUp, "Invert the Y-axis for camera movement.") { When = Gamepad },
        new(Gameplay, Switch, "Invert Look Horizontal", OldSettingsKey.InvertAcross, "Invert the X-axis for camera movement.") { When = Gamepad },
        new(Gameplay, Switch, "Invert Touch Vertical", OldSettingsKey.InvertUp, "Invert the Y-axis for camera movement.") { When = Touch },
        new(Gameplay, Switch, "Invert Touch Horizontal", OldSettingsKey.InvertAcross, "Invert the X-axis for camera movement.") { When = Touch },
        new(Gameplay, Switch, "Auto Sprint", OldSettingsKey.AutoSprint, "Sprint by moving forward.") { When = Buttons },
        new(Gameplay, Switch, "Auto Fire", OldSettingsKey.AutoFire) { When = Touch },
        new(Gameplay, Switch, "Motion Controls", OldSettingsKey.MotionControls, "Used to control the Share Camera while in selfie mode.") { When = Ar },
        new(Gameplay, Switch, "AR Face Tracking", OldSettingsKey.FaceTracking, "Used for facial expressions while using the Share Camera.") { When = Ar },
        new(Gameplay, Switch, "AR Locomotion (Experimental)", OldSettingsKey.ArWalking) { When = Ar, Locked = ByRoom },
        new(Gameplay, Switch, "Host AR Room", OldSettingsKey.ArHost, "Going to ^ARRoom from the Create menu makes you the source for the scanned environment. Anyone else who joins sees surfaces you have scanned.") { When = Ar },
        new(Gameplay, Act, "Recalibrate AR height") { When = Ar, Act = OldSettingsAct.RecalibrateArFloor },
        new(Gameplay, Act, "Customize Touch Buttons") { When = Touch, Gone = true },
        new(Gameplay, Switch, "Hide Control Hints", OldSettingsKey.HideHints, "Hides various on-screen UI elements for a cleaner presentation.") { When = Buttons },
        new(Gameplay, Switch, "Picture In Picture") { When = Screen, Gone = true },
        new(Gameplay, Switch, "Seat Camera Re-centering", OldSettingsKey.SeatRecentering, "While seated, your view will be automatically centered if you look away from the direction a seat is facing for too long. Note, not all seats support this, and it only activates with slight rotations.") { When = Screen },
        new(Gameplay, Text, "Rec Room supports PlayStation, Xbox, and MFi game controllers on iOS 13 and up.") { When = If(OldSettingsHas.Ios), Width = 4 },
        new(Gameplay, Act, "Learn more") { When = If(OldSettingsHas.Ios), Act = OldSettingsAct.ControllerHelp },
        new(Gameplay, Stops, "Sprint input mode", OldSettingsKey.SprintInput, "Hold: sprint by holding the button. Toggle: start or stop sprinting by tapping the button. Press: start sprinting by tapping the button, sprinting stops when movement inputs are released.")
            { When = Buttons, Names = new[] { "Hold", "Toggle", "Press" }, Locked = d => On(d, OldSettingsKey.AutoSprint) ? "Only used while Auto Sprint is off." : "", Later = true },
        new(Gameplay, Switch, "Look acceleration", OldSettingsKey.LookAcceleration) { When = Gamepad, Later = true },
        new(Gameplay, Switch, "Third Person (Beta)", OldSettingsKey.ThirdPerson) { When = d => Screen(d) && Is(d, OldSettingsHas.ThirdPerson), Later = true },
        new(Gameplay, Switch, "Advanced (Classic) Interaction", OldSettingsKey.HandButtons, "Adds buttons to grab objects in a specified hand.") { When = Touch, Later = true },

        // ── Comfort ──
        new(Comfort, Switch, "Fly", OldSettingsKey.ComfortFly) { Locked = NoVignette },
        new(Comfort, Switch, "Climb", OldSettingsKey.ComfortClimb) { Locked = NoVignette },
        new(Comfort, Switch, "Rotate", OldSettingsKey.ComfortRotate) { Locked = NoVignette },
        new(Comfort, Switch, "Walk", OldSettingsKey.ComfortWalk) { Locked = NoVignette },
        new(Comfort, Switch, "Sprint", OldSettingsKey.ComfortSprint) { Locked = NoVignette },
        new(Comfort, Switch, "Vehicle", OldSettingsKey.ComfortVehicle) { Locked = NoVignette },
        new(Comfort, Stops, "Teleport", OldSettingsKey.ComfortTeleport, "Enable vignette or full screen blackout when teleporting.") { Names = Vignettes, Locked = NoVignette },
        new(Comfort, Stops, "Fall", OldSettingsKey.ComfortFall, "Enable vignette or full screen blackout when falling.") { Names = Vignettes, Locked = NoVignette },
        new(Comfort, Stops, "Forces", OldSettingsKey.ComfortForces, "Enable vignette or full screen blackout when bounced, bumped, or pushed.") { Names = Vignettes, Locked = NoVignette },
        new("comfort-foot", Stops, "Comfort Mode", OldSettingsKey.ComfortMode, "Use Comfort Mode to help combat motion sickness.") { Names = new[] { "Off", "Only Vehicles", "On" } },
        new("comfort-foot", Switch, "Vignette", OldSettingsKey.Vignette, "Darkens the edges of your view during the actions picked here.") { Later = true },
        new(ComfortMode, Stops, "Mode", OldSettingsKey.ComfortTechnique) { Names = new[] { "2D", "3D" } },
        new(ComfortMode, Level, "Size", OldSettingsKey.ComfortSize, "Size of the Comfort Effect.") { Names = new[] { "Small", "Large" } },

        // ── Advanced ──
        new(Advanced, Stops, "Graphics Quality", OldSettingsKey.Graphics, "How much detail in-game graphics will have. Better quality settings require more power.") { When = d => Is(d, OldSettingsHas.Graphics) && d.GraphicsNames.Count > 1 },
        new(Advanced, Stops, "Streaming Cam", OldSettingsKey.StreamingCam, "Enables a stream-friendly presentation of the game. The Stream Mixer has more camera options.")
        {
            When = If(OldSettingsHas.StreamingCam), Names = new[] { "Off", "On" },
            Beside = new(Advanced, Act, "Stream Mixer") { Act = OldSettingsAct.StreamMixer },
        },
        new(Advanced, Stops, "Backup Frequency (Minutes)", OldSettingsKey.BackupMinutes, "Control whether recent rooms you own should create a local backup save, and how often.")
            { Names = new[] { "Off", "1", "5", "10", "15", "30" }, Values = new float[] { 0, 1, 5, 10, 15, 30 } },
        new(Advanced, Act, "Help Page", About: "Opens the Rec Room help page in your browser.")
        {
            Act = OldSettingsAct.HelpPage, Detail = _ => "opens in browser",
            Beside = new(Advanced, Act, "Restore Purchases") { Act = OldSettingsAct.RestorePurchases, When = If(OldSettingsHas.Purchases) },
        },
        new(Advanced, Act, "Diagnostics", About: "Show the diagnostics screen for tracking quality.") { When = If(OldSettingsHas.PlayStation), Act = OldSettingsAct.Diagnostics },
        new(Advanced, Switch, "Show names", OldSettingsKey.ShowNames, "Enable/Disable showing players' display names on top of their avatars."),
        new(Advanced, Switch, "Show voice lines", OldSettingsKey.ShowVoiceLines, "Enable/Disable the visuals that appear while other players are speaking.") { When = Grown },
        new(Advanced, Switch, "Matching only on PlayStation™Network", OldSettingsKey.OnlyMyNetwork)
            { When = If(OldSettingsHas.PlayStation), Ask = "Rec Room friends on PlayStation™Network who have not checked this or are on another platform will become unreachable. You will NOT be able to play with them." },
        new(Advanced, Switch, "Matching only on Xbox Live", OldSettingsKey.OnlyMyNetwork)
            { When = If(OldSettingsHas.Xbox), Ask = "Rec Room friends on Xbox Live who have not checked this or are on another platform will become unreachable. You will NOT be able to play with them." },
        new(Advanced, Switch, "Remember this account") { Gone = true },
        new(Advanced, Switch, "Share Cam Gesture", OldSettingsKey.ShareCamGesture, "Hold your hands parallel to each other and squeeze the triggers.") { When = Vr },
        new(Advanced, Switch, "Moderator Display", OldSettingsKey.ModeratorDisplay, "Show \"Volunteer Mod\" over your head.") { When = If(OldSettingsHas.Moderator) },
        new(Advanced, Switch, "VSync Enabled", OldSettingsKey.VSync, "Synchronizes framerate with the refresh rate of your monitor. Helps reduce screen tearing.")
            { When = d => Screen(d) && !Is(d, OldSettingsHas.Ios | OldSettingsHas.Android) },
        new(Advanced, Switch, "Show own nametag in third person", OldSettingsKey.OwnName)
            { When = Screen, Locked = d => On(d, OldSettingsKey.ShowNames) ? "" : "Show names is off.", Later = true },
        new(Advanced, Link, "Authorize Device", About: "Signs you in on another device with the code it shows.") { When = If(OldSettingsHas.OtherDevices), View = "device", Later = true },
        new(Advanced, Act, "Send Game Log") { When = If(OldSettingsHas.GameLog), Act = OldSettingsAct.SendGameLog, Later = true },
        // Ours. Next to the arrows, so it's there on every page of the tab.
        new("advanced-foot", Link, "A/B tests") { View = Tests, When = If(OldSettingsHas.Tests), Detail = _ => "old or new watch", Later = true },
    };

    /// <summary>What's in a tab or sub-page for this player.</summary>
    /// <param name="asItWas">Only what the page of 2022 had.</param>
    public static List<OldSetting> In(string tab, IOldSettingsData data, bool asItWas) =>
        All.Where(s => s.Tab == tab && (asItWas ? !s.Later : !s.Gone) && s.When(data)).ToList();

    public static OldSetting Get(OldSettingsKey key, IOldSettingsData data) =>
        All.FirstOrDefault(s => s.Key == key && s.When(data)) ?? All.First(s => s.Key == key);

    public static string NameOf(IOldSettingsData data, OldSettingsKey key) =>
        data.Choices(key)?.FirstOrDefault(c => c.Id == data.Picked(key)).Name ?? "";
}

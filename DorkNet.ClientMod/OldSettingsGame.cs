// The settings page of the old watch, over the game's own settings.
//
// SettingsModel is what the game's new settings pages are made of: it has a
// property for nearly every setting, and saves and applies what is put there.
// The few that work differently are in Read and Write. DorkNet's own three
// parts are in OldSettingsOurs.
//
// This runs on PCs only, so what a phone or a console has is never there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal sealed class OldSettingsGame : IOldSettingsData
{
    private const string Trouble = "That didn't work. Try again in a moment.";
    private const float Soon = 0.5f, FlagSeconds = 1, LoudSeconds = 0.08f, Patience = 15;
    private const int DesktopOculus = 1, ModeratorDisplay = 3, MicrophoneOn = 2;
    private const string Input_ = "RecRoom.Systems.InputManager", Languages = "PHOFNFMFKLC", Height_ = "RRUI.Data.MeasurePlayerHeightModel";

    /// <summary>Where a setting is in SettingsModel.</summary>
    /// <param name="Numbers">The game's numbers for the names on our page, where they aren't 0, 1, 2.</param>
    /// <param name="Not">Ours is on when the game's is off.</param>
    private sealed record Way(string Property, int[]? Numbers = null, bool Not = false);

    private static readonly Dictionary<OldSettingsKey, Way> Ways = new()
    {
        [OldSettingsKey.Music] = new("MusicVolume"),
        [OldSettingsKey.Sounds] = new("SfxVolume"),
        [OldSettingsKey.Ambience] = new("AmbienceVolume"),
        [OldSettingsKey.Voices] = new("VoiceVolume"),
        [OldSettingsKey.VoicesICanHear] = new("VoicesICanHear", new[] { 0, 4, 1, 2, 3 }), // none, party, favorites, friends, all
        [OldSettingsKey.VoicePitch] = new("PitchModifier"),
        [OldSettingsKey.Microphone] = new("VoiceChat"),
        [OldSettingsKey.SystemMicrophone] = new("UseSystemMicrophone"),
        [OldSettingsKey.MuteGesture] = new("VRMuteWithHandEnabled"),

        [OldSettingsKey.PersonalSpace] = new("PersonalSpaceBubble"),
        [OldSettingsKey.IgnoreBubble] = new("IgnoreBubble"),
        [OldSettingsKey.AppearOnlineTo] = new("AppearOnlineTo"),
        [OldSettingsKey.HeadBob] = new("ScreensHeadBobAmount"),
        [OldSettingsKey.FriendsComeOnline] = new("ReceiveFriendOnlineStatus"),
        [OldSettingsKey.IComeOnline] = new("SendFriendOnlineStatus"),
        [OldSettingsKey.TapToOpenWatch] = new("VRTapToOpenWatch"),
        [OldSettingsKey.WatchNotifications] = new("EnableWatchNotifications"),
        [OldSettingsKey.NoGiftNotifications] = new("DisableGiftNotifications"),
        [OldSettingsKey.NoBubblesForFriends] = new("DisablePersonalBubbleForFriends"),
        [OldSettingsKey.FullBody] = new("PlayerUsesFullBodyAvatar"),
        [OldSettingsKey.WatchSize] = new("VRWatchMenuSize"),
        [OldSettingsKey.OutsideScrollbars] = new("VRExteriorScrollbar"),
        [OldSettingsKey.WatchScrollbarSide] = new("VRScrollbarSidePreference"),
        [OldSettingsKey.ToolScrollbarSide] = new("VRMakerPenScrollbarSidePreference"),
        [OldSettingsKey.TouchGrid] = new("VRTouchShowTactileGrid"),
        [OldSettingsKey.FadeCursor] = new("VRTouchShowTactileCursor", Not: true),
        [OldSettingsKey.QuickClicks] = new("VRTouchTreatCancelAsClick"),
        [OldSettingsKey.TutorialSubtitles] = new("SubtitlesEnabled"),

        [OldSettingsKey.Seated] = new("VRSeatedMode"),
        [OldSettingsKey.Walking] = new("VRMovementMode"),
        [OldSettingsKey.WalkingHand] = new("VRWalkHandMode", new[] { 1, 2 }),
        [OldSettingsKey.ThumbstickWalk] = new("VRThumbstickWalkMode"),
        [OldSettingsKey.AutoSprint] = new("AutoSprint"),
        [OldSettingsKey.SwipeRotate] = new("VRSwipeRotateEnabled"),
        [OldSettingsKey.MotionTurn] = new("VRMotionTurnEnabled"),
        [OldSettingsKey.Strafe] = new("VRStrafe"),
        [OldSettingsKey.RoomCenter] = new("VRShowRoomCenter"),
        [OldSettingsKey.TouchToTeleport] = new("VRTouchpadTeleportEnabled"),
        [OldSettingsKey.NaturalGrip] = new("VRNaturalGrip"),
        [OldSettingsKey.StabilizeHands] = new("VRStabilizeHandsEnabled"),
        [OldSettingsKey.ThumbstickScrolling] = new("VRThumbstickScrolling"),
        [OldSettingsKey.GripTurning] = new("VRContinuousRotationMode"),
        [OldSettingsKey.VehicleInput] = new("VRVehicleInputMethod"),
        [OldSettingsKey.InteractLabels] = new("VRInteractLabels"),
        [OldSettingsKey.LegacyFlying] = new("VRLegacyFlyingEnabled"),
        [OldSettingsKey.EmoteHand] = new("ExpressoMenuHandedness"),
        [OldSettingsKey.InvertUp] = new("InvertCameraVertical"),
        [OldSettingsKey.InvertAcross] = new("InvertCameraHorizontal"),
        [OldSettingsKey.AutoFire] = new("AutoFire"),
        [OldSettingsKey.MotionControls] = new("ScreensMotionControls"),
        [OldSettingsKey.FaceTracking] = new("ARFaceTracking"),
        [OldSettingsKey.ArWalking] = new("ARRoomScale"),
        [OldSettingsKey.ArHost] = new("ARHost"),
        [OldSettingsKey.HideHints] = new("ScreensMinimalHUD"),
        [OldSettingsKey.SeatRecentering] = new("ScreensSeatCameraRecenteringEnabled"),
        [OldSettingsKey.SprintInput] = new("ManualSprintInputMode"),
        [OldSettingsKey.LookAcceleration] = new("CameraAccelerationGamepad"),
        [OldSettingsKey.ThirdPerson] = new("ThirdPersonOptIn"),
        [OldSettingsKey.HandButtons] = new("ShowPerHandInteractControlsTouch"),

        [OldSettingsKey.ComfortFly] = new("VRComfortFly"),
        [OldSettingsKey.ComfortClimb] = new("VRComfortClimb"),
        [OldSettingsKey.ComfortRotate] = new("VRComfortRotate"),
        [OldSettingsKey.ComfortWalk] = new("VRComfortWalk"),
        [OldSettingsKey.ComfortSprint] = new("VRComfortSprint"),
        [OldSettingsKey.ComfortVehicle] = new("VRComfortVehicles"),
        [OldSettingsKey.ComfortTeleport] = new("VRComfortTeleport"),
        [OldSettingsKey.ComfortFall] = new("VRFallComfortMode"),
        [OldSettingsKey.ComfortForces] = new("VRForcesComfortMode"),
        [OldSettingsKey.ComfortMode] = new("VRComfortMode"),
        [OldSettingsKey.ComfortTechnique] = new("VRComfortTechnique"),
        [OldSettingsKey.ComfortSize] = new("VRComfortEffectSize"),
        [OldSettingsKey.Vignette] = new("VRComfortEnabled"),

        [OldSettingsKey.Graphics] = new("QualitySetting", new[] { 1, 3 }),
        [OldSettingsKey.StreamingCam] = new("StreamingCamera"),
        [OldSettingsKey.ShowNames] = new("ShowNames"),
        [OldSettingsKey.ShowVoiceLines] = new("ShowVoiceLines"),
        [OldSettingsKey.OnlyMyNetwork] = new("SiloedMatchmaking"),
        [OldSettingsKey.ShareCamGesture] = new("VRShareCameraGestureEnabled"),
        [OldSettingsKey.VSync] = new("ScreensVsyncEnabled"),
        [OldSettingsKey.OwnName] = new("ShowOwnNameInThirdPerson"),
    };

    /// <summary>The kinds of notification the watch may show.</summary>
    private static readonly Dictionary<OldSettingsKey, int> Kinds = new()
    {
        [OldSettingsKey.Invites] = 1, [OldSettingsKey.FriendRequests] = 2, [OldSettingsKey.FriendOnline] = 4, [OldSettingsKey.Cheers] = 8,
        [OldSettingsKey.Rooms] = 16, [OldSettingsKey.Subscriptions] = 32, [OldSettingsKey.Events] = 64, [OldSettingsKey.Clubs] = 128,
        [OldSettingsKey.CreatorFeedback] = 256, [OldSettingsKey.RoomNotifications] = 512,
    };

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<OldSettingsKey, (float Value, float Until)> _values = new();
    private readonly Dictionary<string, (object Value, float Until)> _kept = new();
    private readonly Dictionary<string, object> _locales = new();
    private IReadOnlyList<(string, string)>? _languages;
    private string? _language;
    private (string Scheme, OldSettingsInput Input, OldSettingsControls Controls)? _controls;
    private object? _juniors; // the answer about them, a yes or no
    private float _askedJuniors;
    private object? _heights; // between which heights the game believes it
    private bool _lookedForHeights;
    private float? _measuring;
    private bool _startedMeasuring;
    private Action<string>? _say; // whoever pressed last gets the game's messages
    private static bool _told;

    private OldSettingsGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, text => _say?.Invoke(text));
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("settings", ui => new OldSettingsMenu(new OldSettingsGame(ui)));

    private float Now => Plex.Now(_ui);
    private OldModel Settings => _models.Need("Settings", "SettingsModel", _ => { });
    private OldModel Player_ => _models.Need("Player", "RRUI.Data.GlobalModel", _ => { });
    private OldModel Reports => _models.Need("Reports", "RRUI.Data.BugReportingVisibilityModel", _ => { });

    /// <summary>A model gets hold of the game's settings only in the frame
    /// after it was made; reading them before is a mistake.</summary>
    /// <summary>The player's body on a screen; null in a headset.</summary>
    private static object? ScreenPlayer() => OldGame.Unloaded("RecRoom.LocalPlayerController", "get_ScreenPlayerControllerInstance", "RecRoom.ScreenPlayerController");

    private bool Ready => Player_ is not null && Settings.Get("KDBDEJDNABM") is not null;

    /// <summary>For one setting or one question: the rest works without it.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("settings: " + what, otherwise, read);

    /// <summary>Reads something at most every so many seconds.</summary>
    private T Kept<T>(string what, float seconds, T otherwise, Func<T> read) where T : notnull
    {
        if (_kept.TryGetValue(what, out var kept) && Now < kept.Until) return (T)kept.Value;
        var value = Or(what, otherwise, read);
        _kept[what] = (value, Now + seconds);
        return value;
    }

    /// <summary>Does what a press asked for, and says so if it can't.</summary>
    private void Do(string what, Action<string> say, Action act)
    {
        _say = say;
        if (!Or(what, false, () => { act(); return true; })) say(Trouble);
        _values.Clear();
        _kept.Clear();
    }

    public void Close()
    {
        _models.Drop();
        _values.Clear();
        _kept.Clear();
        _locales.Clear();
        (_languages, _language, _controls, _juniors, _heights, _lookedForHeights, _say) = (null, null, null, null, null, false, null);
        (_measuring, _startedMeasuring) = (null, false);
    }

    // ── Who plays, and on what ──

    public OldSettingsHas Has
    {
        get
        {
            if (_kept.TryGetValue("flags", out var kept) && Now < kept.Until) return _has;
            if (!Ready) return _has = AtOnce();
            var watch = Stopwatch.StartNew();
            _has = Flags();
            _kept["flags"] = (_has, Now + FlagSeconds);
            if (!_told)
            {
                _told = true;
                Mod.Log.Msg($"[menus] settings: {OldSettingsTable.All.Count(s => !s.Gone && s.When(this))} for this player, on {((_has & OldSettingsHas.Vr) != 0 ? "a headset" : "a screen")}, {OldSettingsOurs.Tests.Count} test settings, {watch.ElapsedMilliseconds} ms");
            }
            return _has;
        }
    }

    private OldSettingsHas _has;

    /// <summary>What is known before the models are ready: enough for a link
    /// to a page that only some have.</summary>
    private OldSettingsHas AtOnce()
    {
        var has = OldSettingsHas.None;
        if (Or("Vr", false, () => Settings.Is("InVRMode"))) has |= OldSettingsHas.Vr;
        if (has != 0 && Or("Height", false, () => Heights() is not null)) has |= OldSettingsHas.Height;
        if (Plex.Ready() is not null) has |= OldSettingsHas.Videos;
        if (OldSettingsOurs.HasThemes) has |= OldSettingsHas.Themes;
        if (OldSettingsOurs.Tests.Count > 0) has |= OldSettingsHas.Tests;
        return has;
    }

    private OldSettingsHas Flags()
    {
        var has = AtOnce();
        void If(OldSettingsHas flag, Func<bool> read) { if (Or(flag.ToString(), false, read)) has |= flag; }
        var it = Settings;
        If(OldSettingsHas.Junior, () => it.Is("IsJunior"));
        If(OldSettingsHas.Moderator, () => Player_.Is("LocalAccountIsModerator"));
        If(OldSettingsHas.FullBody, () => Player_.Is("FullBodyAvatarsEnabled"));
        If(OldSettingsHas.SystemMicrophone, () => Convert.ToInt32(Player_.Get("CurrentHardwareType")) == DesktopOculus);
        If(OldSettingsHas.Graphics, () => !it.Is("QualitySettingsHardwareOverriden"));
        If(OldSettingsHas.StreamingCam, () => it.Is("CanUseStreamingCamera"));
        If(OldSettingsHas.PicksMovement, () => it.Is("CanChangeMovementMode") && it.Is("RoomSupportsWalkAndTeleport"));
        If(OldSettingsHas.VoicesSetByRoom, () => it.Is("VoiceVolumeOverriden"));
        If(OldSettingsHas.Purchases, () => it.Is("CanRestorePurchases"));
        // Send Game Log stays away: the game sends it to its makers, not to our server.
        If(OldSettingsHas.Languages, () => OldGame.Static("MFADOFJBIGO", "JECCPDGBEOP") is true);
        has |= OldSettingsHas.OtherDevices; // for "Use Code" on the old login screen
        if ((has & OldSettingsHas.Vr) != 0)
        {
            has |= OldSettingsHas.Thumbsticks;
            If(OldSettingsHas.Trackpad, () => it.Is("VRTouchpadTeleportSupported"));
            If(OldSettingsHas.Strafe, () => it.Is("VRStrafeModeAllowed"));
            If(OldSettingsHas.RoomCalibration, () => it.Is("VRUsesRoomCalibration"));
            If(OldSettingsHas.NaturalGrip, () => OldGame.Call(Inputs(), "get_VRNaturalGripSupported") is true);
        }
        else
        {
            If(OldSettingsHas.ControlSchemes, () => it.Is("CanChangeControlScheme"));
            If(OldSettingsHas.ThirdPerson, () => ScreenPlayer() is { } player && OldGame.Get(player, "IsThirdPersonOptInRequired") is true);
        }
        return has;
    }

    private static object Inputs() => OldGame.Static(Input_, "get_Instance") ?? throw new InvalidOperationException("the game has no input yet");

    public OldSettingsInput Input => Kept("input", Soon, OldSettingsInput.Mouse, () => Convert.ToInt32(OldGame.Get(Inputs(), "ScreensInputMode")) switch
    {
        0 => OldSettingsInput.Gamepad,
        2 => OldSettingsInput.Touch,
        _ => OldSettingsInput.Mouse,
    });

    public OldSettingsVoice Voice => !Ready ? OldSettingsVoice.Fine : Kept("voice", Soon, OldSettingsVoice.Fine, () =>
        Settings.Is("IsVoiceChatBanned") ? OldSettingsVoice.Banned
        : Settings.Is("IsPlatformCommunicationRestricted") ? OldSettingsVoice.AccountRestricted
        : Or("role", false, () => Settings.Get("PlayerRoleDef") is { } role && OldGame.Call(OldGame.As(role, "ELIDAHFNALF"), "GPJKPJIHCAC") is false) ? OldSettingsVoice.MutedByRole
        : !Settings.Is("HasMicrophoneAccess") ? OldSettingsVoice.NoPermission
        : OldSettingsVoice.Fine);

    public float Loudness => Kept("loudness", LoudSeconds, 0f, () => OldGame.Static("Player", "get_LocalPlayer") is { } me && _ui.Alive(me)
        ? Math.Clamp(Convert.ToSingle(OldGame.Get(me, "AudioMaxForFrame")), 0, 1) : 0);

    // ── The settings ──

    public IReadOnlyList<string> GraphicsNames { get; } = new[] { "Low", "High" };

    public float Get(OldSettingsKey setting)
    {
        // Moved while the page is open, by a hand on the slider.
        if (setting == OldSettingsKey.Videos) return VideoVolume.Own;
        var now = Now;
        if (_values.TryGetValue(setting, out var known) && now < known.Until) return known.Value;
        if (!Ready) return float.NaN;
        var value = Or(setting.ToString(), float.NaN, () => Read(setting));
        _values[setting] = (value, now + Soon);
        return value;
    }

    public void Set(OldSettingsKey setting, float value, Action<string> say)
    {
        if (setting == OldSettingsKey.Videos)
        {
            if (Plex.Ready() is { } b) VideoVolume.Set(b, value);
            return;
        }
        if (setting == OldSettingsKey.AvoidJuniors) SetJuniors(value > 0.5f, say);
        else Do("setting " + setting, say, () => Write(setting, value));
    }

    private float Read(OldSettingsKey setting)
    {
        var it = Settings;
        if (Ways.TryGetValue(setting, out var way)) return Number(way, it.Get(way.Property));
        if (Kinds.TryGetValue(setting, out var kind)) return OldGame.Call(it.It, "IsWatchNotificationCategoryEnabled", kind) is true ? 1 : 0;
        switch (setting)
        {
            case OldSettingsKey.Theme: return OldSettingsOurs.Theme;
            case OldSettingsKey.LoginScreen: return OldLogin.Picked;
            case OldSettingsKey.MakerPenMenus: return OldPen.Picked;
            case OldSettingsKey.AvoidJuniors: return Juniors();
            case OldSettingsKey.Sensitivity:
            case OldSettingsKey.SensitivityAcross: return Across(it.Get("CameraSensitivity")!, "x");
            case OldSettingsKey.SensitivityUp: return Across(it.Get("CameraSensitivity")!, "y");
            case OldSettingsKey.SwipeMode: return !it.Is("VRSwipeRotateSnap") ? 2 : Convert.ToInt32(it.Get("VRSwipeRotateSnapIncrement")) > 45 ? 1 : 0;
            case OldSettingsKey.BackupMinutes: return Math.Max(0, Convert.ToSingle(it.Get("AutosaveInterval")) / 60);
            case OldSettingsKey.ModeratorDisplay: return Convert.ToInt32(it.Get("DeveloperDisplayMode")) == ModeratorDisplay ? 1 : 0;
            case OldSettingsKey.Language or OldSettingsKey.ControlScheme: return 0; // picked by name
            default: throw new ArgumentOutOfRangeException(setting.ToString());
        }
    }

    private void Write(OldSettingsKey setting, float value)
    {
        var it = Settings.It;
        if (Ways.TryGetValue(setting, out var way))
        {
            OldGame.Set(it, way.Property, OldGame.Get(it, way.Property) switch
            {
                bool => value > 0.5f != way.Not,
                float => value,
                _ => way.Numbers?[(int)value] ?? (int)value,
            });
            return;
        }
        if (Kinds.TryGetValue(setting, out var kind))
        {
            OldGame.Call(it, "SetWatchNotificationCategory", kind, value > 0.5f);
            return;
        }
        switch (setting)
        {
            case OldSettingsKey.Theme: OldSettingsOurs.Theme = (int)value; break;
            case OldSettingsKey.LoginScreen: OldLogin.Picked = (int)value; break;
            case OldSettingsKey.MakerPenMenus: OldPen.Picked = (int)value; break;
            case OldSettingsKey.Sensitivity: Turn("x", "y"); break; // the mouse has one speed for both
            case OldSettingsKey.SensitivityAcross: Turn("x"); break;
            case OldSettingsKey.SensitivityUp: Turn("y"); break;
            case OldSettingsKey.SwipeMode:
                OldGame.Set(it, "VRSwipeRotateSnap", value < 2);
                if (value < 2) OldGame.Set(it, "VRSwipeRotateSnapIncrement", value < 1 ? 45 : 90);
                break;
            case OldSettingsKey.BackupMinutes:
                // Off keeps how often it was, as the game does: a negative number.
                var seconds = Convert.ToSingle(OldGame.Get(it, "AutosaveInterval"));
                OldGame.Set(it, "AutosaveInterval", value > 0 ? value * 60 : -(seconds == 0 ? 300 : Math.Abs(seconds)));
                break;
            case OldSettingsKey.ModeratorDisplay: OldGame.Set(it, "DeveloperDisplayMode", value > 0.5f ? ModeratorDisplay : 0); break;
            default: throw new ArgumentOutOfRangeException(setting.ToString());
        }

        void Turn(params string[] ways)
        {
            var speed = OldGame.Get(it, "CameraSensitivity")!;
            foreach (var way in ways) Part(speed, way).SetValue(speed, value);
            OldGame.Set(it, "CameraSensitivity", speed);
        }
    }

    private static float Number(Way way, object? value)
    {
        if (value is bool on) return on != way.Not ? 1 : 0;
        if (value is float level) return level;
        var number = Convert.ToInt32(value);
        // One the page has no name for, such as medium graphics, is at the nearest it has.
        return way.Numbers is { } numbers ? Array.IndexOf(numbers, numbers.OrderBy(n => Math.Abs(n - number)).First()) : number;
    }

    private static float Across(object vector, string way) => Convert.ToSingle(Part(vector, way).GetValue(vector));
    private static FieldInfo Part(object vector, string way) => vector.GetType().GetField(way) ?? throw new MissingFieldException($"{vector.GetType().Name} has no {way}");

    // Whom to be matched with is kept by the server.

    private float Juniors()
    {
        if (_juniors is null) (_juniors, _askedJuniors) = (OldGame.Call(Settings.It, "GetAvoidJuniors"), Now);
        if (_juniors is bool known) return known ? 1 : 0;
        var answer = new OldAnswer(_juniors!);
        if (answer.Done && !answer.Failed && OldGame.Unboxed(OldGame.Field(_juniors!, "KGFIMLECODA")) is bool avoids)
        {
            _juniors = avoids;
            return avoids ? 1 : 0;
        }
        if (Now - _askedJuniors > Patience) _juniors = null; // asks again
        return float.NaN;
    }

    private void SetJuniors(bool avoid, Action<string> say)
    {
        // On its way it can't be told what a press would change.
        if (float.IsNaN(Get(OldSettingsKey.AvoidJuniors))) return;
        Do("setting AvoidJuniors", say, () =>
        {
            var asked = new OldAnswer(OldGame.Call(Settings.It, "ToggleAvoidJuniors", avoid)!);
            _juniors = avoid;
            OldWaiting.Then(_ui, asked, answer =>
            {
                if (answer is { Failed: false }) return;
                _juniors = null;
                _values.Remove(OldSettingsKey.AvoidJuniors);
                say(Trouble);
            });
        });
    }

    // ── Buttons ──

    public void Do(OldSettingsAct act, Action<string> say) => Do(act.ToString(), say, () =>
    {
        switch (act)
        {
            case OldSettingsAct.AllowMicrophone: OldGame.Set(Settings.It, "VoiceChat", MicrophoneOn); break; // the game asks for permission itself
            case OldSettingsAct.JuniorHelp:
            case OldSettingsAct.HelpPage: OldGame.Static("HKFMFPEDLGG", "NKDFBNAPEAO", true); break;
            case OldSettingsAct.RecalibrateRoom: OldGame.Call(Watch_(), "ShowRoomCalibrationDialog"); break;
            case OldSettingsAct.StreamMixer:
                var watch = Watch_();
                OldGame.Call(watch, "PushFlow", OldMenusInGame.Flow(watch, "RecRoom.Systems.StreamingCamera.SpectatorWatchUIFlow"), null);
                break;
            case OldSettingsAct.RestorePurchases: OldGame.Call(Settings.It, "RestorePurchases"); break;
            case OldSettingsAct.SendGameLog:
                if (OldMenusInGame.Has("report")) OldMenus.Open("report", "bug");
                else OldMenusInGame.Theirs("ShowScreenAndGoToBugReporting");
                break;
            case OldSettingsAct.GamesOwnPage: OldMenusInGame.Theirs("ShowScreenAndGoToSettings", true); break;
            case OldSettingsAct.CloseFirstSettings: OldMenus.Open("settings", ""); break;
            default: throw new NotSupportedException($"{act} isn't for a PC");
        }
    });

    private object Watch_() => _ui.AnyWatch() ?? throw new InvalidOperationException("there is no watch");

    // ── Languages and control schemes ──

    public IReadOnlyList<(string Id, string Name)>? Choices(OldSettingsKey setting) => setting == OldSettingsKey.Language
        ? _languages ??= Or("languages", new List<(string, string)>(), () =>
        {
            foreach (var locale in OldGame.Items(OldGame.Static(Languages, "OPHKPPDMNML", Localization(), false)))
                _locales[Locale(locale)] = locale;
            return _locales.Select(l => (l.Key, OldGame.Static(Languages, "NPKMAJBHEAE", l.Value) as string is { Length: > 0 } name ? name : l.Key)).ToList();
        })
        : Kept<IReadOnlyList<(string, string)>>("schemes", Soon, Array.Empty<(string, string)>(), () =>
            Schemes().Select(s => (Key(s), OldGame.Get(s, "controlSchemeName") as string is { Length: > 0 } name ? name : Key(s))).ToList());

    public string Picked(OldSettingsKey setting) => setting == OldSettingsKey.Language
        ? _language ??= Or("language", "", () => OldGame.Static(Languages, "LOCHLKHAHHM", Localization()) is { } locale ? Locale(locale) : "")
        : Kept("scheme", Soon, "", () => Scheme() is { } scheme ? Key(scheme) : "");

    public void Pick(OldSettingsKey setting, string id, Action<string> say) => Do("picking " + setting, say, () =>
    {
        if (setting == OldSettingsKey.Language)
        {
            // The second is where it was picked, for the game's statistics.
            OldGame.Static(Languages, "FFLINKPKCED", _locales[id], "settings");
            _language = id;
        }
        else OldGame.Set(Settings.It, "ScreensControlSchemeKey", id);
    });

    private static object Localization() => OldGame.Static("UnityEngine.Localization.Settings.LocalizationSettings", "get_Instance") ?? throw new InvalidOperationException("no languages yet");
    private static string Locale(object locale) => OldGame.Get(locale, "LocaleName") as string ?? "";
    private static string Key(object scheme) => OldGame.Get(scheme, "key") as string ?? "";

    /// <summary>Those for what the player holds, a mouse or a gamepad.</summary>
    private List<object> Schemes()
    {
        var input = Input switch { OldSettingsInput.Gamepad => 0, OldSettingsInput.Touch => 2, _ => 1 };
        return OldGame.Items(OldGame.Get(Inputs(), "ScreensControlSchemesArray")).Where(s => OldGame.Get(s, "devOnly") is not true
            && OldGame.Items(OldGame.Get(s, "supportedInputMethods")).Any(m => Convert.ToInt32(m) == input)).ToList();
    }

    private object? Scheme()
    {
        var (all, key) = (Schemes(), Settings.Text("ScreensControlSchemeKey"));
        return all.Find(s => Key(s) == key) ?? all.FirstOrDefault();
    }

    public OldSettingsControls? Controls
    {
        get
        {
            if (!Ready) return null;
            // The game's pictures of controllers are only in its new page.
            if ((Has & OldSettingsHas.Vr) != 0) return new("VR Controls", null, Array.Empty<OldSettingsBinding>());
            var (input, scheme) = (Input, Picked(OldSettingsKey.ControlScheme));
            if (_controls is { } known && known.Scheme == scheme && known.Input == input) return known.Controls;
            var title = input switch { OldSettingsInput.Gamepad => "Gamepad Controls", OldSettingsInput.Touch => "Touch Controls", _ => "Keyboard, Mouse Controls" };
            var controls = new OldSettingsControls(title, null, Or("controls", new List<OldSettingsBinding>(), () => Bindings(input)));
            _controls = (scheme, input, controls);
            return controls;
        }
    }

    /// <summary>What each key or button does, in the order the game has the
    /// actions in.</summary>
    private List<OldSettingsBinding> Bindings(OldSettingsInput input)
    {
        if (Scheme() is not { } scheme || input == OldSettingsInput.Touch) return new();
        var property = input == OldSettingsInput.Gamepad ? "gamepadInputType" : "keyboardMouseInputType";
        var buttons = OldGame.Items(OldGame.Call(scheme, "MDAMGHEAAOL")).Select(b => (Action: Id(b, "actionTypeId"), Button: OldSettingsButtons.Name($"{OldGame.Get(b, property)}")))
            .Where(b => b.Button.Length > 0).ToLookup(b => b.Action, b => b.Button);
        var does = new List<(string Button, List<string> Does)>();
        foreach (var action in OldGame.Items(OldGame.Get(OldGame.Get(Inputs(), "ScreenPlayerActionDefinitions")!, "screenPlayerActions")))
        {
            if (OldGame.Get(action, "playerFacingName") as string is not { Length: > 0 } name) continue;
            foreach (var button in buttons[Id(action, "actionId")].Distinct())
            {
                if (does.Find(d => d.Button == button).Does is not { } list) does.Add((button, list = new()));
                if (!list.Contains(name)) list.Add(name);
            }
        }
        return does.Select(d => new OldSettingsBinding(d.Button, string.Join(", ", d.Does))).ToList();

        static int Id(object of, string property) => OldGame.Get(of, property) is { } id ? Convert.ToInt32(OldGame.Call(id, "GetHashCode")) : 0;
    }

    // ── One's height ──

    /// <summary>The game's limits for it. The model needs them, and only the
    /// game's own page hands them to its one.</summary>
    private object? Heights()
    {
        if (_lookedForHeights) return _heights;
        _lookedForHeights = true;
        var type = OldGame.Type("PlayerHeightConfig");
        var find = OldGame.Type("UnityEngine.Resources").GetMethods().First(m => m.Name == "FindObjectsOfTypeAll" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return _heights = OldGame.Items(find.Invoke(null, new[] { Game.TypeOf(type) })).Select(h => Game.As(h, type)).FirstOrDefault();
    }

    public OldSettingsHeight Height
    {
        get
        {
            if (!Ready) return new(OldSettingsStage.Before, 0, "");
            if (_measuring is { } since) return Or("measuring", new OldSettingsHeight(OldSettingsStage.Before, 0, ""), () => Measured(since));
            return new(OldSettingsStage.Before, 0, Kept("height", Soon, "", () => Convert.ToSingle(Settings.Get("MeasuredPlayerHeightMeters")) is > 0 and var meters ? Words(meters) : ""));
        }
    }

    private OldSettingsHeight Measured(float since)
    {
        var (model, passed) = (HeightModel(), Now - since);
        if (!_startedMeasuring)
        {
            if (model.Get("SettingsManager") is null) return new(OldSettingsStage.Measuring, 0, "");
            _startedMeasuring = true;
            _measuring = Now;
            OldGame.Call(model.It, "MeasurePlayerHeight");
            return new(OldSettingsStage.Measuring, 0, "");
        }
        // The game may take a moment to get going.
        if (Convert.ToInt32(model.Get("CurrentMeasuringStage")) == 1 || passed < 1)
            return new(OldSettingsStage.Measuring, Math.Clamp(passed / Math.Max(1, Convert.ToSingle(model.Get("MeasurementDurationTime"))), 0, 1), "");
        if (!model.Is("HasMeasuredPlayerHeight"))
        {
            LeaveHeight();
            return new(OldSettingsStage.Before, 0, "");
        }
        return new(OldSettingsStage.After, 1, model.Is("MeasuredPlayerHeightIsTooTall") ? "Over " + Words(Convert.ToSingle(OldGame.Get(_heights!, "MaxHeight")))
            : model.Is("MeasuredPlayerHeightIsTooShort") ? "Under " + Words(Convert.ToSingle(OldGame.Get(_heights!, "MinHeight")))
            : Words(Convert.ToSingle(model.Get("MeasuredPlayerHeight"))));
    }

    private OldModel HeightModel() => _models.Need("Height", Height_, it => OldGame.Set(it, "heightConfig", Heights()));
    private static string Words(float meters) => OldGame.Static("AHLHCMBPEMI", "ANGNEGNMCEB", meters) as string ?? "";

    public void MeasureHeight()
    {
        HeightModel();
        (_measuring, _startedMeasuring) = (Now, false);
    }

    public void KeepHeight()
    {
        OldGame.Call(HeightModel().It, "SaveMeasuredPlayerHeight");
        _startedMeasuring = false; // nothing to stop anymore
        LeaveHeight();
    }

    public void LeaveHeight()
    {
        if (_startedMeasuring && _models.Known("Height") is { } model) Or("leaving the height", false, () => { OldGame.Call(model.It, "AFDELEIELLH"); return true; });
        (_measuring, _startedMeasuring) = (null, false);
        _kept.Remove("height");
        _models.Forget("Height");
    }

    // ── Phones ──

    public IReadOnlyList<(string Name, bool On)>? PhoneNotifications(out string? problem)
    {
        problem = "These are for phones.";
        return Array.Empty<(string, bool)>();
    }

    public void SetPhoneNotification(int which, bool on, Action<string> say) { }
    public void LoadPhoneNotifications() { }

    // ── Another device ──

    public void AuthorizeDevice(string code, Action<string?> done)
    {
        var asked = Or("another device", null, () => new OldAnswer(OldGame.Static("LBNJFPOLCDL", "BJMMDKNPCLD", code.Trim().ToUpper(CultureInfo.InvariantCulture))!));
        if (asked is null) { done(Trouble); return; }
        OldWaiting.Then(_ui, asked, answer => done(answer switch
        {
            null => "No answer from the server. Try again in a moment.",
            { Failed: true } => answer.Problem is { Length: > 0 } why ? why : "That code didn't work. Check it and try again.",
            _ => null,
        }));
    }

    // ── A/B tests ──

    public IReadOnlyList<OldSettingsTest> Tests => OldSettingsOurs.Tests;
    public OldSettingsTestValue TestValue(OldSettingsTest test) => OldSettingsOurs.Value(test);
    public bool IsOwn(OldSettingsTest test) => OldSettingsOurs.IsOwn(test);
    public void SetTest(OldSettingsTest test, string? value, Action<string> say) => Do("setting a test", say, () => OldSettingsOurs.Set(test, value));
    public void StepTest(OldSettingsTest test, int by, Action<string> say) => Do("setting a test", say, () => OldSettingsOurs.Step(test, by));
    public void ResetTests(Action<string> say) => Do("resetting the tests", say, SplitTests.Reset);
    public bool TestsRun => SplitTests.Running;
    public bool TestsWantRestart => OldSettingsOurs.WantRestart;
    public OldSettingsWatch Watch => (OldSettingsWatch)SplitTests.Watch;
    public void PickWatch(OldSettingsWatch watch, Action<string> say) =>
        Do("picking the watch", say, () => SplitTests.Set(WatchStyle.Test, WatchStyle.Settings((WatchStyle.Style)watch)));
}

// The pages on the camera itself: what it sees, the photo it took, its
// settings and the photo roll.
using System;

namespace DorkNet.ClientMod;

internal sealed class OldShareCameraMenu : OldPhotosPages
{
    private readonly IOldShareCameraData _camera;

    public OldShareCameraMenu(IOldShareCameraData camera, IOldPhotosData photos) : base(photos) => _camera = camera;

    protected override string Start(string arg) => arg == "roll" && _camera.HasPhotoRoll ? "roll" : "camera";

    protected override void Draw(Box all)
    {
        if (DrawShared(all)) return;
        switch (View)
        {
            case "roll": Roll(all); break;
            case "settings" or "controls" or "developer": Settings(all); break;
            case "taken" when _camera.State == OldShareCameraState.Review: Full(all, _camera.Taken); break;
            default: Camera(all); break;
        }
    }

    protected override void TakeKey(Box at) => B.Key("take", at, "Take a photo", () => Go("camera"), OldPaint.Main, size: at.H > 70 ? 34 : 28, icon: OldIcons.Camera);

    private void Camera(Box all)
    {
        switch (_camera.State)
        {
            case OldShareCameraState.Live or OldShareCameraState.Taking: Live(all); break;
            case OldShareCameraState.Review: Review(all); break;
            case OldShareCameraState.Confirm: Asked(all, "Confirm Photo", ""); break;
            case OldShareCameraState.ConfirmProfile: Asked(all, "Profile Picture", "The middle of the photo becomes your profile picture."); break;
            default: Title("Camera"); Middle(all, "The camera is off.\nPick it up to take photos."); break;
        }
    }

    /// <summary>The parts of the old page: what was in its header, the
    /// screen, and the row of buttons.</summary>
    private (Box Head, Box Screen, Box Row) Parts(Box all)
    {
        const float head = 66, row = 90;
        var at = all.Below(head, 22).Above(row, 26);
        var width = Math.Min(at.W, at.H * Wide);
        return (all.Top(head), new(at.X + (at.W - width) / 2, at.Y, width, width / Wide), all.Foot(row));
    }

    private void Live(Box all)
    {
        Title("Camera");
        var (head, screen, row) = Parts(all);
        var taking = _camera.State == OldShareCameraState.Taking;
        var three = _camera.HasPhotoRoll ? 3 : 2;
        if (_camera.HasPhotoRoll) B.Key("roll", head.Part(0, 3), "Photo Roll", () => Enter("roll"), OldPaint.Go, size: 30, icon: OldPhotosIcons.Photos);
        B.Key("settings", head.Part(three - 2, three), "Settings", () => Enter("settings"), OldPaint.Go, size: 30, icon: OldIcons.Gear);
        B.Key("hide", head.Part(three - 1, three), "Hide Camera", _camera.Hide, size: 30, icon: OldIcons.Close);

        if (_camera.NoUse is { } reason) Blind(screen, reason);
        else if (_camera.Covered) Blind(screen, "Lens is covered!\nMove back");
        else
        {
            B.Picture("screen", screen, _camera.Live);
            if (_camera.CountsDown > 0) B.Word("count", screen, _camera.CountsDown.ToString(), 260, OldWatchUi.Align.Middle);
        }

        var may = _camera.NoUse is null && !taking;
        B.Key("tripod", row.Part(0, 3), "Tripod mode", _camera.Tripod, _camera.TripodUp ? OldPaint.Main : OldPaint.Tool, detail: "Freezes camera in place", icon: OldPhotosIcons.Tripod, size: 30, usable: may);
        B.Key("take", row.Part(1, 3), taking ? "Taking photo…" : _camera.CountsDown > 0 ? "Get ready…" : "Take photo", _camera.TakePhoto, OldPaint.Main, icon: OldIcons.Camera, size: 36,
            usable: may && !_camera.Covered && _camera.CountsDown == 0);
        B.Key("selfie", row.Part(2, 3), "Selfie mode", () => _camera.SetSelfie(!_camera.Selfie), _camera.Selfie ? OldPaint.Main : OldPaint.Tool, detail: "Flips the camera view", icon: OldPhotosIcons.Flip, size: 30, usable: may);
    }

    /// <summary>The screen with nothing on it, and why.</summary>
    private void Blind(Box screen, string says)
    {
        B.Panel("blind", screen, solid: .7f);
        Middle(screen.Inset(60, 0), says);
    }

    private void Review(Box all)
    {
        Title("Review Photo");
        var (head, screen, row) = Parts(all);
        var i = 0;
        Box Next() => head.Part(i++, 3);
        B.Key("print", Next(), _camera.NoPrint is null ? "Print Photo" : "Can't print here", () => Do("Printing…", _camera.Print, ""), size: 30, icon: OldPhotosIcons.Print, usable: _camera.NoPrint is null && !Busy);
        if (_camera.CanUseAsPicture) B.Key("use", Next(), "Set Profile", _camera.UseAsPicture, OldPaint.Go, size: 30, icon: OldIcons.Person, usable: !Busy);
        if (_camera.CanShareOutside) B.Key("share", Next(), "Share via...", () => Do("", _camera.ShareOutside, ""), size: 30, usable: !Busy);

        B.Tile("taken", screen, _camera.Taken, "", () => Enter("taken"));

        B.Key("save private", row.Part(0, 3), "Save private", () => Save(false), OldPaint.Tool, detail: "Only you can view this photo", size: 32, usable: !Busy);
        B.Key("save public", row.Part(1, 3), "Save public", () => Save(true), OldPaint.Main, detail: "Everyone can view this photo", size: 32, usable: !Busy);
        B.Key("delete", row.Part(2, 3), "Delete", _camera.Discard, OldPaint.Danger, detail: "Take another one", size: 32, usable: !Busy);
    }

    private void Save(bool isPublic)
    {
        string? saved = null;
        Do("Uploading…", done => _camera.Save(isPublic, (name, problem) => { saved = name; done(problem); }),
            isPublic ? "Saved to Photo Roll as public!" : "Saved to Photo Roll as private!", () => { if (saved is not null) Enter("photo:" + saved); });
    }

    private void Asked(Box all, string title, string says)
    {
        Title(title);
        Decide(all, _camera.Taken, says, _camera.Cancel, () => Do("Saving…", _camera.Confirm, "Picture updated!"));
    }

    private void Roll(Box all)
    {
        Title("Photo Roll");
        var tools = all.Top(ToolHeight);
        var list = Photos.Photos(OldPhotosFrom.Mine, "", Sort, false);
        if (list is not { Items.Count: 0 }) SortKey(tools.Left(300));
        Grid(all.Below(ToolHeight, 22), tools, $"photos {Sort}", list, "Looks like you haven't taken any photos yet.\nWhy not take your first photo today?", take: true);
    }

    // ── Settings ──

    private void Settings(Box all)
    {
        Title("Camera Settings");
        var tabs = all.Top(TabHeight);
        void Tab(int i, string name, string view) => B.Key("tab " + view, tabs.Part(i, _camera.Developer ? 3 : 2), name, () => Swap(view), view == View ? OldPaint.Main : OldPaint.Go, size: 32);
        Tab(0, "Photo Options", "settings");
        Tab(1, "Control Settings", "controls");
        if (_camera.Developer) Tab(2, "Developer", "developer");

        var at = all.Below(TabHeight, 24);
        var row = 0;
        const int rows = 7;
        Box Next() => at.Row(row++, rows, 16);
        void Switch(OldShareCameraSwitch what, string name, string detail = "") => Toggle("" + what, Next(), name, _camera.Get(what), on => _camera.Set(what, on), detail);
        void Pick(OldShareCameraPick what, string name, params string[] choices)
        {
            var line = Next();
            const float names = 360;
            line = line.Inset(0, Math.Max(0, (line.H - 66) / 2));
            B.Word(what + " name", line.Left(names), name, 32, shrink: 22);
            var keys = line.RightOf(names, 20);
            for (var i = 0; i < choices.Length; i++)
            {
                var choice = i;
                B.Key($"{what} {i}", keys.Part(i, choices.Length, 24), choices[i], () => _camera.Set(what, choice), _camera.Get(what) == i ? OldPaint.Main : OldPaint.Go, size: 30);
            }
        }

        if (View == "controls")
        {
            if (_camera.InVr)
            {
                Switch(OldShareCameraSwitch.SnapGesture, "Snap Gesture", "Hold both hands up and squeeze the trigger to instantly take a photo");
                Pick(OldShareCameraPick.MenuSize, "VR Menu Size", "Small", "Big");
            }
            else
            {
                Switch(OldShareCameraSwitch.WalkWithView, "Selfie walking relative to preview", "Walk the way it looks in the picture");
                Switch(OldShareCameraSwitch.AimWithViewAcross, "Selfie aim relative to preview (horizontal)", "Left and right as in the picture");
                Switch(OldShareCameraSwitch.AimWithViewUp, "Selfie aim relative to preview (vertical)", "Up and down as in the picture");
            }
            if (_camera.HasFaceTracking) Switch(OldShareCameraSwitch.FaceTracking, "AR Face Tracking", "Use your device's AR camera for facial expressions and composition");
            return;
        }
        if (View == "developer")
        {
            Pick(OldShareCameraPick.Framerate, "Preview Framerate", "15FPS", "30FPS", "60FPS", "Unlimited");
            Switch(OldShareCameraSwitch.AutoResolution, "Automatic resolution", "Picked for the device");
            if (!_camera.Get(OldShareCameraSwitch.AutoResolution)) Pick(OldShareCameraPick.Resolution, "Preview Resolution", "288P", "360P", "720P");
            return;
        }
        // The timer and the films were on the old settings page.
        Pick(OldShareCameraPick.Timer, "Timer", "Off", "3s", "5s", "10s");
        Pick(OldShareCameraPick.Zoom, "Zoom", "0.5x", "0.75x", "1x", "2x");
        Pick(OldShareCameraPick.Guides, "Composition Guides", "Off", "Grid", "Square", "Circle");
        Switch(OldShareCameraSwitch.Tripod, "Tripod", "Take a hands-free photo by dropping the camera");
        Switch(OldShareCameraSwitch.MirrorSelfie, "Mirror Selfie Preview", "View selfies like looking in a mirror. The photo itself is never mirrored.");
        Switch(OldShareCameraSwitch.AutoSmile, "Auto smile", "Automatically smile when looking at a nearby Share Camera (including a friend's!)");
        var last = Next();
        last = last.Inset(0, Math.Max(0, (last.H - 72) / 2));
        B.Key("films", last.Left(440), "Films", _camera.ChooseFilm, OldPaint.Go, size: 30, detail: _camera.CanChooseFilm ? "Choose film from your backpack" : "Not while a game is running", usable: _camera.CanChooseFilm);
        B.Word("session", last.RightOf(440, 40), "Photo options last until you leave the game", 26, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);
    }
}

// What the pages on the camera need from the game.
using System;

namespace DorkNet.ClientMod;

/// <summary>What the camera is doing. Confirm: someone asked for a photo,
/// such as the profile picture or the one of a room.</summary>
internal enum OldShareCameraState { Off, Live, Taking, Review, Confirm, ConfirmProfile }

/// <summary>Settings with a few choices, counted from 0.</summary>
internal enum OldShareCameraPick { Timer, Zoom, Guides, MenuSize, Framerate, Resolution }

/// <summary>Settings that are on or off.</summary>
internal enum OldShareCameraSwitch { Tripod, MirrorSelfie, AutoSmile, WalkWithView, AimWithViewAcross, AimWithViewUp, SnapGesture, FaceTracking, AutoResolution }

internal interface IOldShareCameraData
{
    OldShareCameraState State { get; }
    /// <summary>What the lens sees, and the photo just taken. Neither comes
    /// from the image host: whoever hosts these pages knows them.</summary>
    string Live { get; }
    string Taken { get; }
    /// <summary>Why the camera can't be used here, or null.</summary>
    string? NoUse { get; }
    /// <summary>A wall or a hand is in front of the lens.</summary>
    bool Covered { get; }
    /// <summary>Seconds until it takes the photo, 0 when no timer runs.</summary>
    int CountsDown { get; }
    bool Selfie { get; }
    bool TripodUp { get; }
    bool InVr { get; }
    bool HasFaceTracking { get; }
    bool Developer { get; }
    /// <summary>The photo roll is switched on by the server.</summary>
    bool HasPhotoRoll { get; }
    bool CanShareOutside { get; }
    bool CanUseAsPicture { get; }
    /// <summary>Why it can't be printed now, or null.</summary>
    string? NoPrint { get; }
    /// <summary>False while a game is running or loading.</summary>
    bool CanChooseFilm { get; }

    void TakePhoto();
    void SetSelfie(bool on);
    void Tripod();
    void Hide();
    /// <summary>Ends with the photo's name, or with what went wrong.</summary>
    void Save(bool isPublic, Action<string?, string?> done);
    void Discard();
    void Print(Action<string?> done);
    void ShareOutside(Action<string?> done);
    /// <summary>The photo becomes the profile picture once it's confirmed.</summary>
    void UseAsPicture();
    void Confirm(Action<string?> done);
    void Cancel();
    void ChooseFilm();

    int Get(OldShareCameraPick setting);
    void Set(OldShareCameraPick setting, int choice);
    bool Get(OldShareCameraSwitch setting);
    void Set(OldShareCameraSwitch setting, bool on);
}

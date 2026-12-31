// Reports. The old watch has pages of its own for reporting a player, room or
// event, and they still work; this has what they don't cover: photos, clubs,
// custom clothing, inventions (that page only works with the Maker Pen out), a
// moderator's warning to someone, and the warning or ban one got oneself.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>Opened with "photo:name", "club:id", "clothing:guid",
/// "invention:id", "warn:id" (moderators), "status"; "player:id", "room:id"
/// and "event:id" go to the game's own pages.</summary>
internal sealed class OldReportMenu : OldPeopleLook
{
    private const string FairWarning = "You CANNOT undo this action. Players who send false reports or abuse the reporting system will be penalized.";


    private readonly IOldReportData _data;
    private string _kind = "", _id = "", _reason = "", _details = "";
    private string? _opening;
    private bool _busy, _covered;
    private int _drawnSinceOpen = -1;

    public OldReportMenu(IOldReportData data) => _data = data;

    protected override string Start(string arg)
    {
        var parts = arg.Split(':', 2);
        (_kind, _id) = (parts[0], parts.Length > 1 ? parts[1] : "");
        (_reason, _details, _opening, _busy, _covered, _drawnSinceOpen) = ("", "", "Opening the report page…", false, false, -1);
        ForgetPages();
        B.SetField("details", "");
        switch (_kind)
        {
            case "photo" or "club" or "clothing" or "invention" or "warn" or "status": return _kind;
            case "player" or "room" or "event":
                _data.OpenGames(_kind, _id, problem =>
                {
                    if (problem is null) _drawnSinceOpen = 0;
                    else _opening = problem;
                });
                return "opened";
            case "bug" or "log": return "bug";
            default: return "nothing";
        }
    }

    protected override void Closed()
    {
        _data.Close();
        _covered = true;
    }

    protected override void Draw(Box all)
    {
        switch (View)
        {
            case "photo": Photo(all); break;
            case "club" or "clothing" or "invention" or "warn": Form(all); break;
            case "ready-made": ReadyMade(all); break;
            // They go to Rec Room's own people, whom nothing reaches any more.
            case "bug": Title("Report Bug"); Middle(all, "Bug reports and game logs can't be sent from this server.\n\nTell the people who run it what went wrong instead."); break;
            case "status": Status(all); break;
            case "sent": Sent(all); break;
            case "opened": Opened(all); break;
            default: Title("Report"); Middle(all, "This can't be reported from here.\n\nOpen the player, room or photo and press Report there."); break;
        }
    }

    /// <summary>The game's own page comes on top of this one, which has
    /// nothing left to say once that is closed.</summary>
    private void Opened(Box all)
    {
        Title("Report");
        Middle(all, _opening!);
        if (_drawnSinceOpen < 0) return;
        if (_covered || ++_drawnSinceOpen > 10) { _drawnSinceOpen = -1; Leave(); }
    }

    private void Sent(Box all)
    {
        Title(_kind == "warn" ? "Warn Player" : "Report");
        Middle(all, _kind switch
        {
            "warn" => "The warning is on its way. They have to confirm it before they can go on.",
            _ => "Thanks for your report. We will investigate.",
        });
    }

    private void Finished(string? problem)
    {
        _busy = false;
        if (problem is null) Swap("sent");
        else Say(problem);
    }

    // ── A photo: no reasons, only whether to ──

    private void Photo(Box all)
    {
        Title("Report photo?");
        if (_data.Thing(_kind, _id) is not { } photo) { Middle(all, _data.Problem ?? Loading); return; }
        var foot = all.Foot(90);
        var area = all.Above(90, 28);
        var tall = Math.Min(area.H - 74, area.W * 9 / 16);
        B.Picture("photo", new(area.X + (area.W - tall * 16 / 9) / 2, area.Y, tall * 16 / 9, tall), photo.Picture);
        B.Word("photo by", area.Foot(58), photo.Name, 30, OldWatchUi.Align.Middle, shrink: 20);
        B.Key("yes", foot.Inset(400, 0), "Report", () => { _busy = true; _data.Send(_kind, _id, "", "", Finished); }, OldPaint.Danger, usable: !_busy, icon: OldIcons.Flag);
    }

    // ── A club, clothing, or a warning: why, and what happened ──

    private void Form(Box all)
    {
        var warn = _kind == "warn";
        var thing = _data.Thing(_kind, _id);
        Title(thing is null ? (warn ? "Warn Player" : "Report") : (warn ? "Warn " : "Report ") + thing.Name);
        if (thing is null) { Middle(all, _data.Problem ?? Loading); return; }
        if (thing.Mine) { Middle(all, _kind == "club" ? "You cannot report your own club!" : "This is yours, so there is nothing to report."); return; }

        var foot = all.Foot(84);
        var reasons = _data.Reasons(_kind);
        var body = all.Above(84, 26);
        var columns = reasons.Count > 6 ? 3 : 2;
        var rows = (reasons.Count + columns - 1) / columns;
        const float names = 260;
        var (side, tall) = rows > 3 ? (70f, 62f) : (120f, 74f);
        var pictured = !string.IsNullOrEmpty(thing.Picture);
        if (pictured) B.Picture("thing", body.Left(side).Top(side), thing.Picture);
        B.Word("why", pictured ? body.Top(side).RightOf(side, 30) : body.Top(side), warn ? "What did they do?" : "Choose your reason", 38, shrink: 24);

        var grid = body with { Y = body.Y + side + 26, H = rows * tall + (rows - 1) * 22 };
        for (var i = 0; i < reasons.Count; i++)
        {
            var reason = reasons[i];
            B.Key("reason " + i, grid.Row(i / columns, rows, 22).Part(i % columns, columns), reason.Name,
                () => { if (_reason != reason.Key) (_reason, _details) = (reason.Key, ""); }, reason.Key == _reason ? OldPaint.Main : OldPaint.Go, 27);
        }

        var below = body with { Y = grid.Bottom + 30 };
        var ready = _reason.Length > 0 ? _data.Details(_kind, _reason) : Array.Empty<string>();
        if (ready.Count > 0)
        {
            B.Word("details name", below.Top(70).Left(names), "Details", 32);
            B.Key("ready-made", below.Top(70).RightOf(names, 20), _details.Length > 0 ? _details : "Select details", () => Enter("ready-made"), _details.Length > 0 ? OldPaint.Main : OldPaint.Go, 28);
            below = below with { Y = below.Y + 92 };
        }
        B.Word("more name", below.Top(70).Left(names), ready.Count > 0 ? "Anything else" : "What happened", 32, shrink: 22);
        var typed = B.Field("details", below.Top(Math.Clamp(body.Bottom - below.Y, 120, 220)).RightOf(names, 20), "Enter report details here…", limit: 400, lines: true).Trim();
        var says = string.Join("\n", new[] { _details, typed }.Where(text => text.Length > 0));

        B.Key("submit", foot.End(340), "Submit", () =>
        {
            if (_reason.Length == 0) { Say("Pick a reason first"); return; }
            if (says.Length == 0) { Say("Say what happened first"); return; }
            void Send() { _busy = true; _data.Send(_kind, _id, _reason, says, Finished); }
            if (warn) Confirm("Are you sure you want to warn this player?", "Warn", Send, danger: true);
            else Confirm("Confirm report?\n\n" + FairWarning, "Report", Send, danger: true);
        }, _reason.Length > 0 && says.Length > 0 ? OldPaint.Main : NotNow, usable: !_busy);
    }

    private void ReadyMade(Box all)
    {
        var ready = _data.Details(_kind, _reason);
        Title("Select details");
        const int rows = 7;
        var page = Turn("ready", all.Foot(Foot), ready.Count, rows);
        var list = (ready.Count > rows ? all.Above(Foot, 20) : all).Inset(60, 0);
        var tall = Math.Min(80, (list.H - (rows - 1) * 22) / rows);
        for (var i = 0; i < rows && page * rows + i < ready.Count; i++)
        {
            var text = ready[page * rows + i];
            B.Key("ready " + i, list with { Y = list.Y + i * (tall + 22), H = tall }, text, () => { _details = text; Back(); }, text == _details ? OldPaint.Main : OldPaint.Go, 28);
        }
    }

    // ── What moderators did about me ──

    private void Status(Box all)
    {
        Title("Account Status");
        if (_data.Ban is { } ban)
        {
            B.Panel("ban plate", all.Above(150, 24));
            var at = all.Above(150, 24).Inset(50, 30);
            B.Word("ban title", at.Top(130), _data.BanTitle, 40, wrap: true, shrink: 28);
            B.Word("ban text", at.Below(130, 20), ban, 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 24);
            B.Word("ban help", all.Foot(150), "If you think this is a mistake, ask the people who run this server to look at it again.", 30, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
            return;
        }
        if (_data.Warning is not { } warning)
        {
            Middle(all, "Everything is fine: no warnings, and no ban.");
            return;
        }
        var foot = all.Foot(90);
        var plate = all.Above(90, 28);
        B.Panel("warning plate", plate);
        var body = plate.Inset(50, 26);
        B.Word("warning title", body.Top(60), "Warning", 46, OldWatchUi.Align.Middle, color: OldPaint.Heading);
        B.Word("warning why", body.Below(60, 12).Top(120), "You are receiving this message because a moderator witnessed content or behavior that violates our Code of Conduct.", 30, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        B.Word("warning text", body.Below(192, 12).Above(130, 12), warning, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        B.Word("warning rules", body.Foot(120), "Please read the Code of Conduct before acknowledging the warning. Future violations may result in an account ban.", 28, OldWatchUi.Align.Middle, wrap: true, shrink: 22);
        B.Key("acknowledge", foot.Inset(380, 0), "Acknowledge", () =>
        {
            _busy = true;
            _data.Acknowledge(problem => { _busy = false; Say(problem ?? "Thanks. You can go on playing."); });
        }, OldPaint.Main, usable: !_busy);
    }
}

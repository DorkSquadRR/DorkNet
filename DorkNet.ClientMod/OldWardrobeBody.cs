// The wardrobe's pages for the body: colors, shapes, and sliders to move
// eyes, mouth and hat.
using System;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldWardrobeMenu
{
    private static readonly (OldWardrobeMove Move, string Name)[] EyeMoves =
    {
        (OldWardrobeMove.EyesHeight, "Up or down"), (OldWardrobeMove.EyesSpacing, "Space between"), (OldWardrobeMove.EyesSize, "Size"),
    };
    private static readonly (OldWardrobeMove Move, string Name)[] MouthMoves =
    {
        (OldWardrobeMove.MouthHeight, "Up or down"), (OldWardrobeMove.MouthSide, "Left or right"), (OldWardrobeMove.MouthSize, "Size"),
    };
    private static readonly (OldWardrobeMove Move, string Name)[] HatAround =
    {
        (OldWardrobeMove.HatAroundUp, "Up or down"), (OldWardrobeMove.HatAroundSide, "Left or right"),
    };
    private static readonly (OldWardrobeMove Move, string Name)[] HatPlaces =
    {
        (OldWardrobeMove.HatUp, "Up or down"), (OldWardrobeMove.HatSide, "Left or right"), (OldWardrobeMove.HatDepth, "Closer or farther"),
    };
    private static readonly (OldWardrobeMove Move, string Name)[] HatTurns =
    {
        (OldWardrobeMove.HatTilt, "Tilt forward or back"), (OldWardrobeMove.HatTurn, "Turn left or right"), (OldWardrobeMove.HatLean, "Lean to a side"),
    };

    // ── Colors ──

    private void Dyes(Box at, OldWardrobeDye dye)
    {
        const int columns = 7;
        var list = _data.Colors(dye);
        if (list.Items is not { } colors) { if (list.Problem is { } problem) Failed(at, problem); else Middle(at, Loading); return; }
        if (colors.Count == 0) { Failed(at, "There are no colors to pick from right now."); return; }

        var priced = colors.Any(c => !c.Owned);
        if (priced)
        {
            DyeBar(at.Foot(BarHeight), dye, colors.FirstOrDefault(c => !c.Owned && (c.Worn || c.Id == _pickedDye)));
            at = at.Above(BarHeight, 16);
        }

        var words = priced ? 34f : 0;
        const float gap = 24, least = 76, most = 104;
        int Fits(float height) => Math.Max(1, (int)((height + gap) / (least + words + gap)));
        var rows = (colors.Count + columns - 1) / columns;
        if (rows > Fits(at.H))
        {
            var turns = at.Foot(ToolHeight);
            at = at.Above(ToolHeight, 18);
            rows = Fits(at.H);
            colors = colors.Skip(Turn(View, turns, colors.Count, columns * rows) * columns * rows).Take(columns * rows).ToList();
        }
        var grid = at.Top(Math.Min(at.H, rows * (most + words + gap) - gap));
        for (var i = 0; i < colors.Count; i++)
        {
            var color = colors[i];
            var cell = grid.Cell(i, columns, rows, gap);
            var swatch = cell.Above(words, 0);
            // On a pale color the check can't be seen, so there's a frame as well.
            if (color.Worn) B.Panel("color frame " + i, swatch with { X = swatch.X - 12, Y = swatch.Y - 9, W = swatch.W + 24, H = swatch.H + 24 }, OldPaint.Main, 1);
            B.Key("color " + i, swatch, "", () => { _pickedDye = color.Id; _data.Pick(dye, color.Id, Problem); }, color.Rgb, icon: color.Worn ? OldIcons.Check : null);
            if (!color.Owned) B.Word("color price " + i, cell.Foot(words - 8), color.Price is { } price ? Number(price) : "Locked", 23, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
        }
    }

    private void DyeBar(Box at, OldWardrobeDye dye, OldWardrobeColor? picked)
    {
        B.Panel("bar", at);
        var inside = at.Inset(12, 10);
        if (picked is null) B.Word("bar nothing", inside.Inset(12, 0), Note.Length > 0 ? Note : _data.Me.InDorm ? "Colors with a price can be tried on." : "Colors with a price can be tried on in your dorm.", 28, shrink: 22);
        else
        {
            B.Key("bar color", inside.Left(inside.H), "", () => _data.Pick(dye, picked.Id, Problem), picked.Rgb);
            var words = inside.RightOf(inside.H, 20).LeftOf(130);
            B.Word("bar name", words.Top(46), Note.Length > 0 ? Note : picked.Worn ? "Trying this color" : "You don't own this color", 30, shrink: 20, color: Note.Length > 0 ? OldPaint.Heading : OldPaint.White);
            B.Word("bar says", words.Foot(34), picked.Price is { } price ? $"{Number(price)} tokens" : "Not for sale", 25, shrink: 20, color: OldPaint.Heading);
            if (picked.Price is not null) B.Key("bar buy", inside.End(106), "Buy", () => OldMenus.Open("store", "item:" + picked.StoreId), OldPaint.Go, 24, icon: OldIcons.Cart, stacked: true);
        }
    }

    // ── Shapes ──

    private void Shapes(Box at, OldWardrobeShaped shaped)
    {
        var adjust = shaped switch { OldWardrobeShaped.Eyes => "adjust eyes", OldWardrobeShaped.Mouth => "adjust mouth", _ => "" };
        if (adjust.Length > 0)
        {
            B.Key("adjust", at.Foot(76).Left(400), shaped == OldWardrobeShaped.Eyes ? "Adjust Eyes" : "Adjust Mouth", () => Enter(adjust), OldPaint.Go, 32, icon: OldWardrobeIcons.Sliders);
        }
        var body = adjust.Length > 0 ? at.Above(76, 24) : at;
        var list = _data.Shapes(shaped);
        if (list.Items is not { } shapes) { if (list.Problem is { } problem) Failed(body, problem); else Middle(body, Loading); return; }
        if (shapes.Count == 0) { Failed(body, "There is nothing to pick from right now."); return; }

        var columns = shapes.Count <= 6 ? 3 : shapes.Count <= 8 ? 4 : 5;
        var side = (body.W - (columns - 1) * 28) / columns;
        var rows = Math.Max(1, (int)((body.H + 28) / (side + 28)));
        var page = 0;
        if (shapes.Count > columns * rows)
        {
            if (adjust.Length == 0)
            {
                body = at.Above(76, 24);
                rows = Math.Max(1, (int)((body.H + 28) / (side + 28)));
            }
            page = Turn(View, at.Foot(76), shapes.Count, columns * rows);
        }
        var grid = body.Top(rows * (side + 28) - 28);
        for (var i = 0; i < columns * rows && page * columns * rows + i < shapes.Count; i++)
        {
            var shape = shapes[page * columns * rows + i];
            var cell = grid.Cell(i, columns, rows, 28);
            // A picture covers its button, so the color of the button says nothing there.
            if (shape.Worn && shape.Picture is not null) B.Panel("shape frame " + i, cell with { X = cell.X - 12, Y = cell.Y - 9, W = cell.W + 24, H = cell.H + 24 }, OldPaint.Main, 1);
            Shape("shape " + i, cell, shaped, shape, shape.Id.Length == 0 ? "None" : $"{page * columns * rows + i + 1}", () => _data.Pick(shaped, shape.Id, Problem), shape.Worn);
        }
    }

    private void Ears(Box at)
    {
        var row = at.Top(200);
        B.Key("ears on", row.Part(0, 2), "Show my ears", () => _data.Ears = true, _data.Ears ? OldPaint.Main : OldPaint.Go, 34, icon: OldWardrobeIcons.Ear, stacked: true);
        B.Key("ears off", row.Part(1, 2), "Hide my ears", () => _data.Ears = false, _data.Ears ? OldPaint.Go : OldPaint.Main, 34, icon: OldWardrobeIcons.NoEar, stacked: true);
    }

    // ── Moving things ──

    private const float Step = 0.02f;
    /// <summary>The slider in the player's hand. It only counts where it's let go.</summary>
    private (OldWardrobeMove Move, float To)? _slid;

    private void Adjust(Box at, string title, (OldWardrobeMove Move, string Name)[] moves)
    {
        Title(title);
        Sliders(at, moves, 104);
    }

    /// <summary>One slider under the other; what is left below them.</summary>
    private Box Sliders(Box at, (OldWardrobeMove Move, string Name)[] moves, float tall, string heading = "")
    {
        moves = moves.Where(m => _data.CanMove(m.Move)).ToArray();
        if (moves.Length == 0) return at;
        if (heading.Length > 0)
        {
            B.Word("heading " + heading, at.Top(40), heading, 30, shrink: 22, color: OldPaint.Heading);
            at = at.Below(40, 8);
        }
        foreach (var (move, name) in moves)
        {
            var row = at.Top(tall);
            B.Panel("plate " + move, row);
            var inside = row.Inset(24, 0);
            B.Word("name " + move, inside.Left(270), name, 30, shrink: 22);
            var value = _slid is { } slid && slid.Move == move ? slid.To : _data.Moved(move);
            // A hand in the air can't place a slider exactly, so there are small steps too.
            var control = inside.RightOf(270, 20).Inset(0, (tall - 60) / 2);
            B.Key("less " + move, control.Left(66), "", () => _data.Move(move, Math.Max(0, value - Step)), icon: OldIcons.Minus);
            B.Slider("slider " + move, control with { X = control.X + 100, W = control.W - 100 - 66 - 14 }, value, to => _slid = (move, to), left: Release);
            B.Key("more " + move, control.End(66), "", () => _data.Move(move, Math.Min(1, value + Step)), icon: OldIcons.Plus);
            at = at.Below(tall, 12);
        }
        return at.Below(0, 10);
    }

    private void Release()
    {
        if (_slid is not { } slid) return;
        _slid = null;
        _data.Move(slid.Move, slid.To);
    }

    private void AdjustHat(Box at, bool turning)
    {
        Title("Adjust Hat");
        var tabs = at.Top(TabHeight);
        B.Key("tab place", tabs.Part(0, 2, 24), "Move", () => Swap("adjust hat"), turning ? OldPaint.Go : OldPaint.Main, 32);
        B.Key("tab turn", tabs.Part(1, 2, 24), "Turn", () => Swap("turn hat"), turning ? OldPaint.Main : OldPaint.Go, 32);
        var body = at.Below(TabHeight, 20);
        var worn = _data.Worn(OldWardrobeSlot.Hat);
        if (worn is not { CanAdjust: true }) { Middle(body.Top(300), worn is null ? "You're not wearing a hat." : "This hat can't be moved."); return; }

        if (!turning)
        {
            const float tall = 80;
            var under = Sliders(Sliders(body, HatAround, tall, "Slide it around your head"), HatPlaces, tall, "Then move it from there");
            if (HatAround.Concat(HatPlaces).Any(m => !_data.CanMove(m.Move))) B.Word("fixed", under.Top(40), "This hat can't be moved in every direction.", 26, shrink: 20);
            return;
        }
        body = Sliders(body, HatTurns, 104);
        Toggle("legacy", body.Top(RowHeight), "Legacy position", _data.LegacyHat, _ => _data.SetLegacyHat(), "Where the hat sat before hats could be moved. It may look odd.", usable: !_data.LegacyHat);
        if (_data.HelmetHair is not null) Toggle("helmet hair", body.Below(RowHeight, 20).Top(RowHeight), "Helmet hair", _data.HelmetHair == true, _data.SetHelmetHair, "Hair that fits under the helmet.");
    }
}

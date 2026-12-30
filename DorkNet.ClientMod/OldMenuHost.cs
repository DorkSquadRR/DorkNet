// Puts a menu on the old watch.
using System;

namespace DorkNet.ClientMod;

internal sealed class OldMenuHost
{
    private const float DrawSeconds = 0.1f;

    public readonly object Node;
    private readonly OldWatchUi _ui;
    private readonly OldMenu _menu;
    private readonly OldBoard _board;
    private float _next;
    private bool _shown, _gone;

    public OldMenuHost(OldWatchUi ui, object watch, string name, OldMenu menu, Func<Action, Action> safe)
    {
        (_ui, _menu, OldIcons.Ui) = (ui, menu, ui);
        Node = ui.NewPage(watch, $"[DorkNet{name}Screen]", back =>
        {
            if (_gone) back(); // nothing works in here any more, but the way out stays
            else safe(() =>
            {
                _next = 0;
                if (!_menu.GoBack()) back();
            })();
        });
        var area = ui.NewNode(Node, "Menu");
        ui.Wants(area, stretchX: 1, stretchY: 1);
        _board = new OldBoard(ui, ui.PagePrefab(watch, "EventsScreen"), area, press => safe(() => { _next = 0; press(); }));
        _menu.Attach(_board, title => ui.Title(Node, title), () => ui.GoBack(Node));
    }

    public bool Shown
    {
        get => _shown;
        set
        {
            if (_shown == value) return;
            _shown = value;
            if (value) return;
            _board.Rest();
            _menu.End();
        }
    }

    public void Open(object watch, string arg)
    {
        _menu.Begin(arg);
        _next = 0;
        _ui.Push(watch, Node);
    }

    /// <summary>After too many mistakes: only the header is left.</summary>
    public void GiveUp()
    {
        _gone = true;
        _board.Clear();
    }

    public void Update(float now)
    {
        if (_gone || now < _next) return;
        _next = now + DrawSeconds;
        var height = _board.Fit();
        if (height > 0) _menu.Update(now, height);
    }
}

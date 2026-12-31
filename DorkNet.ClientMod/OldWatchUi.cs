// Building blocks for pages on the old watch (AGUI, from before 2022); see
// VideoOldWatchPage.cs for how a page gets in there.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

/// <summary>Building blocks of the old watch.</summary>
internal sealed partial class OldWatchUi : WatchUi
{
    /// <summary>TextMeshPro's numbers for where a text goes.</summary>
    public enum Align { Left = 513, Middle = 514, Right = 516, TopLeft = 257, Top = 258 }

    private readonly MethodInfo _top, _onStack, _push, _pop, _pages, _pageName, _pagePrefab;
    private readonly MethodInfo _prepare, _setHeader, _background, _setBackground, _scanline, _setScanline, _setTitle, _back;
    private readonly MethodInfo _setKeyClick, _setBaseColor, _pressed, _pointedAt;
    private readonly MethodInfo _oldWholeSteps, _slid, _slideMoved, _slideLeft;
    private readonly MethodInfo _fontSize, _autoSize, _smallest, _largest, _align;
    private readonly MethodInfo _cut, _setScale, _setPosition;
    private readonly MethodInfo _fieldLines, _fieldWords, _wanted;
    private readonly FieldInfo _tall;
    private readonly ConstructorInfo _newKeyClick, _newSlid, _newSlide, _newVector3;
    private readonly Type _pageType, _homeType, _headerType, _keyType, _keyBase, _slider3dType, _handleType;

    public OldWatchUi(Func<string, Type?> resolve) : base(resolve)
    {
        var watch = T("RecRoom.Core.WatchUI");
        _top = M(watch, "PeekFlow");
        _onStack = M(watch, "IsFlowOnStack", "StackedUIFlowBase");
        _push = M(watch, "PushFlow", "StackedUIFlowBase", "String");
        _pop = M(watch, "PopFlow");
        _pages = M(watch, "get_flowResources");
        var page = T("AGUI.StackedUI.StackedUIBase+FlowPrefabResourceReference");
        _pageName = M(page, "get_TypeName");
        _pagePrefab = M(page, "NJPKDACAEMF");

        _pageType = T("WatchUIFlow");
        _homeType = T("AGUI.StackedUI.HomeScreenFlow");
        _prepare = M(_pageType, "Initialize", "StackedUIBase");
        _setHeader = M(_pageType, "set_screenHeader", "ScreenHeader");
        (_background, _setBackground) = (M(_pageType, "get_backgroundColor"), M(_pageType, "set_backgroundColor", "Color"));
        (_scanline, _setScanline) = (M(_pageType, "get_largeScanlineColor"), M(_pageType, "set_largeScanlineColor", "Color"));
        _headerType = T("ScreenHeader");
        _setTitle = M(_headerType, "set_Title", "String");
        _back = M(_headerType, "Button_Back");

        _keyType = T("AGUI.StackedUI.Button3D");
        _setKeyClick = M(_keyType, "set_OnClick", "OnButton3DClick");
        _newKeyClick = C(ParameterType(_setKeyClick));
        _keyBase = T("AGUI.StackedUI.Button3DBase");
        _setBaseColor = M(_keyBase, "set_BaseColor", "Color");
        _pressed = M(_keyBase, "get_ButtonPressed");
        _pointedAt = M(_keyBase, "get_PointerPressed");

        _slider3dType = T("AGUI.StackedUI.Slider3D");
        _handleType = T("SliderHandleButton");
        _oldWholeSteps = M(_slider3dType, "set_UseWholeNumbers", "Boolean");
        _slid = M(_slider3dType, "set_onValueChanged", "SliderEvent");
        _slideMoved = M(_slider3dType, "set_OnSlider3DValueChanged", "OnSlider3DValueUpdateEvent");
        _slideLeft = M(_slider3dType, "set_OnSlider3DReleased", "OnSlider3DValueUpdateEvent");
        (_newSlid, _newSlide) = (C(ParameterType(_slid)), C(ParameterType(_slideMoved)));

        _fontSize = M(_textType, "set_fontSize", "Single");
        _autoSize = M(_textType, "set_enableAutoSizing", "Boolean");
        _smallest = M(_textType, "set_fontSizeMin", "Single");
        _largest = M(_textType, "set_fontSizeMax", "Single");
        _align = M(_textType, "set_alignment", "TextAlignmentOptions");
        _pictureType = T("UnityEngine.UI.RawImage"); // the old pages show theirs in plain ones
        _cut = M(_pictureType, "set_uvRect", "Rect");
        _setScale = M(T("UnityEngine.Transform"), "set_localScale", "Vector3");
        _newVector3 = C(T("UnityEngine.Vector3"), "Single", "Single", "Single");
        _setPosition = M(_rectType, "set_anchoredPosition3D", "Vector3");
        _fieldLines = M(_fieldType, "set_lineType", "LineType");
        _fieldWords = M(_fieldType, "get_textComponent");
        _wanted = M(_textType, "GetPreferredValues", "String", "Single", "Single");
        _tall = F(_wanted.ReturnType, "y");
    }

    // ── The watch ─────────────────────────────────────────────────────────

    /// <summary>The page on show, as a node.</summary>
    public object? Top(object watch) =>
        _top.Invoke(watch, null) is { } page && !IsNull(page) ? ComponentTransform.Invoke(page, null) : null;

    public bool IsHome(object page) => Part(page, _homeType) is not null;

    /// <summary>Shows a page made here on top of the others. One that is
    /// already open further down is returned to.</summary>
    public void Push(object watch, object page)
    {
        var flow = Part(page, _pageType);
        if (_onStack.Invoke(watch, new[] { flow }) is not true) _push.Invoke(watch, new[] { flow, null });
        else
            for (var i = 0; i < 20 && Top(watch) is { } top && !Same(top, page); i++) _pop.Invoke(watch, null);
    }

    /// <summary>One of the watch's own pages to copy from, which stays as it is.</summary>
    public object PagePrefab(object watch, string name)
    {
        var pages = _pages.Invoke(watch, null);
        for (var i = 0; i < Count(pages); i++)
            if (Item(pages, i) is { } page && _pageName.Invoke(page, null) as string == name && _pagePrefab.Invoke(page, null) is { } prefab && !IsNull(prefab))
                return ComponentTransform.Invoke(prefab, null)!;
        throw new MissingMemberException($"the old watch has no {name}");
    }

    /// <summary>An empty page with a header, not open yet. Back does what
    /// <paramref name="back"/> says; it gets what the button did before.</summary>
    public object NewPage(object watch, string name, Action<Action> back)
    {
        const string like = "PhotoImageScreen";
        var prefab = PagePrefab(watch, like);
        var page = Copy(prefab, ComponentTransform.Invoke(watch, null)!, name, null, like);
        Show(Find(page, "Body"), false);
        var (flow, from) = (AddPart(page, _pageType), Part(prefab, _pageType)!);
        var header = PartBelow(page, _headerType);
        _setHeader.Invoke(flow, new[] { header });
        _setBackground.Invoke(flow, new[] { _background.Invoke(from, null) });
        _setScanline.Invoke(flow, new[] { _scanline.Invoke(from, null) });
        _prepare.Invoke(flow, new[] { watch });
        Click(Find(page, "BackButton"), () => back(() => _back.Invoke(header, null)));
        return page;
    }

    /// <summary>As if Back had been pressed, without asking the page.</summary>
    public void GoBack(object page) => _back.Invoke(PartBelow(page, _headerType), null);

    public void Title(object page, string title)
    {
        var label = Find(page, "TitleText");
        Text(label, title); // also sets the direction and adds the letters
        // The header writes its title again whenever it refreshes.
        _setTitle.Invoke(PartBelow(page, _headerType), new object[] { InDrawingOrder(title).Text });
    }

    // ── Parts ─────────────────────────────────────────────────────────────

    public override void Click(object node, Action done)
    {
        var click = _newKeyClick.Invoke(null);
        _addClick.Invoke(click, new[] { _toAction.Invoke(null, new object[] { done }) });
        _setKeyClick.Invoke(PartBelow(node, _keyType), new[] { click });
    }

    public override void Usable(object node, bool usable) => _interactable.Invoke(PartBelow(node, _keyBase), new object[] { usable });

    /// <summary>The color of a button, as 0xRRGGBB. By itself it takes one on
    /// only when it wakes up.</summary>
    public void Paint(object node, int color)
    {
        _setBaseColor.Invoke(PartBelow(node, _keyBase), new[] { ColorOf(color) });
        _setGraphicColor.Invoke(PartBelow(Find(node, "BG"), _imageType), new[] { ColorOf(color) });
    }

    private object ColorOf(int color) =>
        NewColor.Invoke(new object[] { (color >> 16 & 255) / 255f, (color >> 8 & 255) / 255f, (color & 255) / 255f, 1f });

    /// <summary>How a label writes. With <paramref name="shrink"/> a text that
    /// is too long gets smaller first, down to that size.</summary>
    public void Style(object node, float size, Align align, float shrink = 0)
    {
        var label = PartBelow(node, _textType);
        _autoSize.Invoke(label, new object[] { shrink > 0 });
        _fontSize.Invoke(label, new object[] { size });
        if (shrink > 0)
        {
            _smallest.Invoke(label, new object[] { shrink });
            _largest.Invoke(label, new object[] { size });
        }
        _align.Invoke(label, new[] { Value(_align, (int)align) });
    }

    /// <summary>How high a text gets at this width, with its lines broken.
    /// <paramref name="ruler"/> is a label that is on, but shows nothing.</summary>
    public float TallText(object ruler, string text, float width, float size)
    {
        Style(ruler, size, Align.TopLeft);
        TextFit(ruler, wrap: true);
        return (float)_tall.GetValue(_wanted.Invoke(PartBelow(ruler, _textType), new object[] { text, width, 100000f }))!;
    }

    /// <summary>Lets a field take several lines, which begin at its top.</summary>
    public void FieldLines(object field)
    {
        const int newLines = 2; // Enter begins a new one
        _fieldLines.Invoke(field, new[] { Value(_fieldLines, newLines) });
        foreach (var words in new[] { _fieldWords.Invoke(field, null), _fieldHint.Invoke(field, null) })
        {
            if (words is null || IsNull(words)) continue;
            var label = As(words, _textType);
            _align.Invoke(label, new[] { Value(_align, (int)Align.TopLeft) });
            _wrap.Invoke(label, new object[] { true });
        }
    }

    /// <summary>The events page cuts a strip off the top and bottom.</summary>
    public void WholePicture(object node) =>
        _cut.Invoke(PartBelow(node, _pictureType), new[] { _newRect.Invoke(new object[] { 0f, 0f, 1f, 1f }) });

    public void Scale(object node, float scale) => _setScale.Invoke(node, new[] { _newVector3.Invoke(new object[] { scale, scale, scale }) });

    /// <summary>Puts what is on a button in front of its face, as far as the
    /// button's own text. The face is solid: level with it, a picture flickers
    /// or is hidden. Placing the node later keeps this.</summary>
    public void InFront(object node) => _setPosition.Invoke(As(node, _rectType), new[] { _newVector3.Invoke(new object[] { 0f, 0f, -1f }) });

    /// <summary>A frame without a picture as a plain plate of one color.</summary>
    public void Tint(object node, int color, float solid)
    {
        var frame = PartBelow(node, _pictureType);
        _setTexture.Invoke(frame, new object?[] { null });
        _setGraphicColor.Invoke(frame, new[] { NewColor.Invoke(new object[] { (color >> 16 & 255) / 255f, (color >> 8 & 255) / 255f, (color & 255) / 255f, solid }) });
    }

    public void TextColor(object node, int color) => _setGraphicColor.Invoke(PartBelow(node, _textType), new[] { ColorOf(color) });

    /// <summary>Behind everything else on the same level.</summary>
    public void ToBack(object node) => _setIndex.Invoke(node, new object[] { 0 });

    // ── For what isn't a page ─────────────────────────────────────────────

    /// <summary>All parts of a kind on a node and below it.</summary>
    public IEnumerable<object> PartsIn(object node, Type type) => PartsBelow(node, type);

    public object TransformOf(object gameObject) => GameObjectTransform.Invoke(gameObject, null)!;

    /// <summary>The first node of that name, however far down.</summary>
    public object? Child(object node, string name)
    {
        foreach (var child in Children(node).ToList())
            if ((Name(child) == name ? child : Child(child, name)) is { } found) return found;
        return null;
    }

    /// <summary>A picture with smaller copies of itself, for a surface in a room.</summary>
    public object Load(byte[] image)
    {
        const int rgb24 = 3;
        var texture = NewTexture.Invoke(new[] { 2, 2, Enum.ToObject(TextureFormat, rgb24), true });
        LoadImage.Invoke(null, new[] { texture, Game.Bytes(image) });
        return texture;
    }

    public override object Picture(object node, byte[] image)
    {
        var (texture, frame) = (Decode(image), PartBelow(node, _pictureType));
        _setTexture.Invoke(frame, new[] { texture });
        _setGraphicColor.Invoke(frame, new[] { ColorOf(0xFFFFFF) });
        return texture;
    }

    /// <summary>The old slider moves in steps with a mark for each, and tells
    /// the page it is from.</summary>
    public override object Slider(object node)
    {
        var slider = PartBelow(node, _slider3dType);
        _oldWholeSteps.Invoke(slider, new object[] { false });
        _wholeSteps.Invoke(slider, new object[] { false });
        _slid.Invoke(slider, new[] { _newSlid.Invoke(null) });
        foreach (var tell in new[] { _slideMoved, _slideLeft }) tell.Invoke(slider, new[] { _newSlide.Invoke(null) });
        _slideFrom.Invoke(slider, new object[] { 0f });
        _slideUpTo.Invoke(slider, new object[] { 1f });
        foreach (var mark in Children(Find(node, "Background")).ToList()) Show(mark, false);
        return slider;
    }

    /// <summary>By the pointer, or by a hand on its handle.</summary>
    public override bool Held(object slider)
    {
        if (base.Held(slider)) return true;
        var handle = PartBelow(ComponentTransform.Invoke(slider, null)!, _handleType);
        return _pressed.Invoke(handle, null) is true || _pointedAt.Invoke(handle, null) is true;
    }
}

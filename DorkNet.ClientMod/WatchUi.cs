// Building blocks for pages in the game's own watch menu.
//
// The 2023 watch is made of two generations of UI: the older AGUI flows, and
// RRUI, whose current look is its "2.0" components (Prefabs/WatchMenu/
// Components and Pages; the _RRUI1.0 folder next to them is out of use). A
// page here is put together from copies of 2.0 parts that ship with the game,
// so colours, fonts, sounds, hover effects and VR input are the game's own.
//
// What a copied part shows comes from "...ModelController" components, which
// tie it to one of the game's models and would keep overwriting our texts.
// Copy takes those off before the copy ever wakes up.
//
// Like everything in this project, by reflection only; members are looked up
// once and listed in Missing when a game version lacks them. "Node" below is
// a UnityEngine.Transform.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;

namespace DorkNet.ClientMod;

internal class WatchUi : Plex.Bindings
{
    /// <summary>Text sizes of the watch's theme.</summary>
    public enum Size { XXS, XS, S, M, L, XL }

    // The bindings that make a copy work rather than overwrite it: which
    // scroll bar suits the input device in use, and VR thumbstick scrolling.
    private static readonly string[] Harmless = { "GlobalModelController", "ScrollManagerModelController" };

    private readonly Dictionary<Type, object> _il2CppTypes = new();
    private readonly Dictionary<string, object> _shelves = new();
    private readonly Dictionary<string, float> _loadAgain = new();
    private const float LoadAgainSeconds = 20;
    private object? _workbench;

    private readonly MethodInfo _translateFrom; // the game's own addition to TextMeshPro
    private readonly MethodInfo _getName, _dontDestroy, _setHideFlags, _destroyNow, _instantiate, _load;
    private readonly MethodInfo _componentsIn, _addComponent, _activeSelf, _il2CppType, _typeName;
    private readonly MethodInfo _parent, _setParent, _child, _childCount, _index;
    protected readonly MethodInfo _setIndex;
    private readonly MethodInfo _anchorMin, _anchorMax, _pivot, _anchored, _getAnchored, _sizeDelta, _rect, _rectWidth, _rectHeight;
    private readonly MethodInfo _newFontAsset, _spareFonts, _rightToLeft;
    private readonly MethodInfo _fontFace, _setFontFace, _facePoints, _ascent, _setAscent, _descent, _setDescent, _lineHeight, _setLineHeight;
    private readonly ConstructorInfo _newFont;
    protected readonly MethodInfo _wrap;
    private readonly MethodInfo _setText, _getText, _overflow, _margin, _upright, _labelSize, _toggleSize;
    private readonly MethodInfo _slideTo, _slidTo, _held;
    protected readonly MethodInfo _wholeSteps, _slideFrom, _slideUpTo;
    private readonly MethodInfo[] _sliderLinks;
    private readonly MethodInfo _setClick, _setToggle;
    protected readonly MethodInfo _addClick, _interactable, _toAction;
    protected readonly MethodInfo _fieldText, _setFieldText, _fieldLimit, _fieldHint;
    private readonly MethodInfo _minWidth, _minHeight, _preferredWidth, _preferredHeight, _flexibleWidth, _flexibleHeight;
    private readonly MethodInfo _padding, _alignment, _spacing, _controlWidth, _controlHeight, _expandWidth, _expandHeight;
    private readonly MethodInfo _fitWidth, _fitHeight;
    private readonly MethodInfo _scrollContent, _scrollView, _scrollX, _scrollY, _scrollMode, _scrollSpeed;
    private readonly MethodInfo _showPicture, _newSprite, _setSprite, _toObject, _loadPixels, _upload;
    protected readonly MethodInfo _setTexture, _setGraphicColor;
    private readonly ConstructorInfo _newObject, _newVector2, _newVector4, _newPadding, _newClick;
    protected readonly ConstructorInfo _newRect;
    private readonly FieldInfo _x2, _y2;
    protected readonly Type _textType;
    protected Type _pictureType;
    protected readonly Type _imageType, _rectType;
    protected readonly Type _fieldType;
    private readonly Type _screenTextType, _labelType, _buttonType, _toggleType, _behaviourType, _sliderType, _gameSliderType;
    private readonly Type _elementType, _rowType, _columnType, _groupType, _fitterType, _scrollType, _gameObjectType;

    // The watch's pages. A page's address (Uri) is a chain of Routes plus
    // data; a Route is a GUID that RoutesConfig turns into a prefab.
    private readonly MethodInfo _goTo, _browserOf, _isAt, _address, _addressData, _views, _configs, _setRouteId, _setViewId, _setViewName, _setViewPrefab, _parseGuid, _routeId, _sameId;
    private readonly MethodInfo _wrapperCanvas, _isOn;
    private readonly Type _wrapperType;
    private readonly ConstructorInfo _newRoute, _newId, _newView, _newPrefabRef, _newAddress;

    // The old watch, which a game may run with instead (see OldWatchUi).
    private readonly MethodInfo _watch, _watchOpen, _watchIsNew;

    // The room we're in, and what we may do there.
    private readonly MethodInfo _currentRoom, _myRole, _roomIsLocal;
    private readonly Type _roomModelType;

    public WatchUi(Func<string, Type?> resolve) : base(resolve)
    {
        var unityObject = T("UnityEngine.Object");
        _getName = M(unityObject, "get_name");
        _dontDestroy = M(unityObject, "DontDestroyOnLoad", "Object");
        _setHideFlags = M(unityObject, "set_hideFlags", "HideFlags");
        _destroyNow = M(unityObject, "DestroyImmediate", "Object");
        _instantiate = M(unityObject, "Instantiate", "Object", "Transform", "Boolean");
        _load = M(T("UnityEngine.AddressableAssets.Addressables"), "InstantiateAsync", "Object", "Transform", "Boolean", "Boolean");
        _gameObjectType = T("UnityEngine.GameObject");
        _newObject = C(_gameObjectType, "String");
        _componentsIn = M(_gameObjectType, "GetComponentsInChildren", "Type", "Boolean");
        _addComponent = M(_gameObjectType, "AddComponent", "Type");
        _activeSelf = M(_gameObjectType, "get_activeSelf");
        var il2CppObject = T("Il2CppSystem.Object");
        _il2CppType = M(il2CppObject, "GetIl2CppType");
        _typeName = M(T("Il2CppSystem.Reflection.MemberInfo"), "get_Name");
        _toObject = M(il2CppObject, "op_Implicit", "String");
        _behaviourType = T("UnityEngine.MonoBehaviour");

        var transform = T("UnityEngine.Transform");
        _parent = M(transform, "get_parent");
        _setParent = M(transform, "SetParent", "Transform", "Boolean");
        _child = M(transform, "GetChild", "Int32");
        _childCount = M(transform, "get_childCount");
        _index = M(transform, "GetSiblingIndex");
        _setIndex = M(transform, "SetSiblingIndex", "Int32");
        _rectType = T("UnityEngine.RectTransform");
        _anchorMin = M(_rectType, "set_anchorMin", "Vector2");
        _anchorMax = M(_rectType, "set_anchorMax", "Vector2");
        _pivot = M(_rectType, "set_pivot", "Vector2");
        _anchored = M(_rectType, "set_anchoredPosition", "Vector2");
        _getAnchored = M(_rectType, "get_anchoredPosition");
        _sizeDelta = M(_rectType, "set_sizeDelta", "Vector2");
        _rect = M(_rectType, "get_rect");
        var vector2 = T("UnityEngine.Vector2");
        _newVector2 = C(vector2, "Single", "Single");
        (_x2, _y2) = (F(vector2, "x"), F(vector2, "y"));
        var rect = T("UnityEngine.Rect");
        _newRect = C(rect, "Single", "Single", "Single", "Single");
        _rectWidth = M(rect, "get_width");
        _rectHeight = M(rect, "get_height");

        _textType = T("TMPro.TMP_Text");
        _setText = M(_textType, "set_text", "String");
        _getText = M(_textType, "get_text");
        _screenTextType = T("TMPro.TextMeshProUGUI");
        _translateFrom = M(_screenTextType, "set_LocalizedStringReference", "LocalizedString");
        _rightToLeft = M(_textType, "set_isRightToLeftText", "Boolean");
        _newFont = C(T("UnityEngine.Font"), "String");
        _newFontAsset = M(T("TMPro.TMP_FontAsset"), "CreateFontAsset", "Font");
        _fontFace = M(T("TMPro.TMP_FontAsset"), "get_faceInfo");
        _setFontFace = M(T("TMPro.TMP_FontAsset"), "set_faceInfo", "FaceInfo");
        var face = ReturnType(_fontFace);
        _facePoints = M(face, "get_pointSize");
        (_ascent, _setAscent) = (M(face, "get_ascentLine"), M(face, "set_ascentLine", "Single"));
        (_descent, _setDescent) = (M(face, "get_descentLine"), M(face, "set_descentLine", "Single"));
        (_lineHeight, _setLineHeight) = (M(face, "get_lineHeight"), M(face, "set_lineHeight", "Single"));
        _spareFonts = M(T("TMPro.TMP_Settings"), "get_fallbackFontAssets");
        _wrap = M(_textType, "set_enableWordWrapping", "Boolean");
        _overflow = M(_textType, "set_overflowMode", "TextOverflowModes");
        _margin = M(_textType, "set_margin", "Vector4");
        _newVector4 = C(T("UnityEngine.Vector4"), "Single", "Single", "Single", "Single");
        _upright = M(_textType, "get_verticalAlignment");
        _labelType = T("RRUI.Theme.LabelTheme");
        _labelSize = M(_labelType, "set_TextSizePalette", "JGEIHLPPBJJ");
        _toggleType = T("RRUI.Theme.ToggleTheme");
        _toggleSize = M(T("RRUI.Theme.ButtonThemeBase"), "set_TextSizePalette", "JGEIHLPPBJJ");
        _setToggle = M(_toggleType, "set_IsActive", "Boolean");
        _buttonType = T("UnityEngine.UI.Button");
        _setClick = M(_buttonType, "set_onClick", "ButtonClickedEvent");
        _newClick = C(ParameterType(_setClick));
        _addClick = M(T("UnityEngine.Events.UnityEvent"), "AddListener", "UnityAction");
        _toAction = M(T("UnityEngine.Events.UnityAction"), "op_Implicit", "Action");
        _interactable = M(T("UnityEngine.UI.Selectable"), "set_interactable", "Boolean");
        _fieldType = T("TMPro.TMP_InputField");
        _fieldText = M(_fieldType, "get_text");
        _setFieldText = M(_fieldType, "set_text", "String");
        _fieldLimit = M(_fieldType, "set_characterLimit", "Int32");
        _fieldHint = M(_fieldType, "get_placeholder");

        _sliderType = T("UnityEngine.UI.Slider");
        _slideTo = M(_sliderType, "SetValueWithoutNotify", "Single");
        _slidTo = M(_sliderType, "get_value");
        _wholeSteps = M(_sliderType, "set_wholeNumbers", "Boolean");
        _slideFrom = M(_sliderType, "set_minValue", "Single");
        _slideUpTo = M(_sliderType, "set_maxValue", "Single");
        _held = M(T("UnityEngine.UI.Selectable"), "get_isPointerDown");
        _gameSliderType = T("RRUI.InputFieldSlider");
        _sliderLinks = new[]
        {
            M(_gameSliderType, "set_inputField", "TMP_InputField"), M(_gameSliderType, "set_minValueLabel", "TextMeshProUGUI"),
            M(_gameSliderType, "set_maxValueLabel", "TextMeshProUGUI"), M(_gameSliderType, "set_currentValueLabel", "TextMeshProUGUI"),
        };

        _elementType = T("UnityEngine.UI.LayoutElement");
        _minWidth = M(_elementType, "set_minWidth", "Single");
        _minHeight = M(_elementType, "set_minHeight", "Single");
        _preferredWidth = M(_elementType, "set_preferredWidth", "Single");
        _preferredHeight = M(_elementType, "set_preferredHeight", "Single");
        _flexibleWidth = M(_elementType, "set_flexibleWidth", "Single");
        _flexibleHeight = M(_elementType, "set_flexibleHeight", "Single");
        _groupType = T("UnityEngine.UI.LayoutGroup");
        _padding = M(_groupType, "set_padding", "RectOffset");
        _alignment = M(_groupType, "set_childAlignment", "TextAnchor");
        _newPadding = C(T("UnityEngine.RectOffset"), "Int32", "Int32", "Int32", "Int32");
        var line = T("UnityEngine.UI.HorizontalOrVerticalLayoutGroup");
        _spacing = M(line, "set_spacing", "Single");
        _controlWidth = M(line, "set_childControlWidth", "Boolean");
        _controlHeight = M(line, "set_childControlHeight", "Boolean");
        _expandWidth = M(line, "set_childForceExpandWidth", "Boolean");
        _expandHeight = M(line, "set_childForceExpandHeight", "Boolean");
        _rowType = T("UnityEngine.UI.HorizontalLayoutGroup");
        _columnType = T("UnityEngine.UI.VerticalLayoutGroup");
        _fitterType = T("UnityEngine.UI.ContentSizeFitter");
        _fitWidth = M(_fitterType, "set_horizontalFit", "FitMode");
        _fitHeight = M(_fitterType, "set_verticalFit", "FitMode");
        _scrollType = T("UnityEngine.UI.ScrollRect");
        _scrollContent = M(_scrollType, "set_content", "RectTransform");
        _scrollView = M(_scrollType, "set_viewport", "RectTransform");
        _scrollX = M(_scrollType, "set_horizontal", "Boolean");
        _scrollY = M(_scrollType, "set_vertical", "Boolean");
        _scrollMode = M(_scrollType, "set_movementType", "MovementType");
        _scrollSpeed = M(_scrollType, "set_scrollSensitivity", "Single");
        _pictureType = T("RRUI.RecNetRawImage");
        _showPicture = M(_pictureType, "BIHDOIBKHDN", "Texture2D"); // what it does with a downloaded picture
        _setTexture = M(_pictureType, "set_texture", "Texture");
        _setGraphicColor = M(_pictureType, "set_color", "Color");
        var texture = T("UnityEngine.Texture2D");
        _loadPixels = M(texture, "LoadRawTextureData", "Il2CppStructArray`1");
        _upload = M(texture, "Apply");
        _imageType = T("UnityEngine.UI.Image");
        _setSprite = M(_imageType, "set_sprite", "Sprite");
        _newSprite = M(T("UnityEngine.Sprite"), "Create", "Texture2D", "Rect", "Vector2");

        var browser = T("RRUI.Data.BrowserModel");
        _goTo = M(browser, "GoTo", "GameObject", "Uri", "Boolean");
        _browserOf = M(browser, "MNBDEOEMIOG", "GameObject");
        _isAt = M(browser, "IsActive", "Route");
        _address = M(browser, "get_Uri");
        _wrapperType = T("RRUI.PageWrapper");
        _wrapperCanvas = M(_wrapperType, "get_Canvas");
        _isOn = M(T("UnityEngine.Behaviour"), "get_enabled");
        var address = T("RRUI.Navigation.Uri");
        _addressData = M(address, "get_Data");
        _newAddress = C(address, "Il2CppReferenceArray`1");
        var route = T("RRUI.Navigation.Route");
        _newRoute = C(route);
        _setRouteId = M(route, "set_viewGuid", "SerializedGuid");
        _routeId = M(route, "get_ViewGuid");
        var id = T("RecRoom.DataStructures.SerializedGuid");
        _newId = C(id, "Guid&");
        _sameId = M(id, "Equals", "SerializedGuid");
        _parseGuid = M(T("Il2CppSystem.Guid"), "Parse", "String");
        var config = T("RRUI.Navigation.RoutesConfig");
        _configs = M(config, "get_Configs");
        _views = M(config, "get__viewMap");
        var view = T("RRUI.Navigation.RoutesConfig+View");
        _newView = C(view);
        _setViewId = M(view, "set_guid", "SerializedGuid");
        _setViewName = M(view, "set_friendlyName", "String");
        _setViewPrefab = M(view, "set_prefabReference", "AssetReference");
        _newPrefabRef = C(T("UnityEngine.AddressableAssets.AssetReference"), "String");

        var watch = T("RecRoom.Core.WatchUI");
        _watch = M(watch, "get_Local");
        _watchOpen = M(watch, "get_FullyVisible");
        _watchIsNew = M(watch, "get_UseRRUIHomeScreen");

        _currentRoom = M(T("RecNet.Matchmaking"), "PLJAKMDEAEG");
        _myRole = M(ReturnType(_currentRoom), "BIBIBNPPPFN");
        _roomModelType = T("RRUI.Data.RoomModel");
        _roomIsLocal = M(_roomModelType, "get_RoomIsLocal");
    }

    // ── The room ──────────────────────────────────────────────────────────

    /// <summary>Owner or co-owner of the room we're in: the game's own test
    /// for its room settings (RoomModel.get_CanEditRoom).</summary>
    public bool OwnsRoom()
    {
        const int coOwner = 30;
        return _currentRoom.Invoke(null, null) is { } room && Convert.ToInt32(_myRole.Invoke(room, null)) >= coOwner;
    }

    /// <summary>Whether a room page shows the room we're in.</summary>
    public bool ShowsThisRoom(object page) => Part(page, _roomModelType) is { } room && _roomIsLocal.Invoke(room, null) is true;

    /// <summary>The old watch while the player looks at it; null when it's
    /// closed or the game runs with the new one. The game decides that once,
    /// when it is first asked, so don't ask before a watch is open.</summary>
    public object? OldWatch() =>
        _watch.Invoke(null, null) is { } watch && !IsNull(watch) && _watchOpen.Invoke(watch, null) is true
        && ActiveInScene.Invoke(ComponentGameObject.Invoke(watch, null), null) is true && _watchIsNew.Invoke(watch, null) is false ? watch : null;

    /// <summary>The player's watch, open or not.</summary>
    public object? AnyWatch() => _watch.Invoke(null, null) is { } watch && !IsNull(watch) ? watch : null;

    // ── Pages ─────────────────────────────────────────────────────────────

    public object NewRoute(Guid id)
    {
        var route = _newRoute.Invoke(null);
        _setRouteId.Invoke(route, new[] { NewId(id) });
        return route;
    }

    /// <summary>Makes a route of ours open a prefab. Safe to repeat.</summary>
    public void Register(Guid id, string name, string prefab)
    {
        _configs.Invoke(null, null); // reads the game's own routes first, which fills the map
        var views = _views.Invoke(null, null) ?? throw new InvalidOperationException("the watch has no routes yet");
        if (Has(views, NewGuid(id))) return;
        var view = _newView.Invoke(null);
        _setViewId.Invoke(view, new[] { NewId(id) });
        _setViewName.Invoke(view, new object[] { name });
        _setViewPrefab.Invoke(view, new[] { _newPrefabRef.Invoke(new object[] { prefab }) });
        Put(views, NewGuid(id), view);
    }

    public bool SameRoute(object? a, object? b) =>
        a is not null && b is not null && _routeId.Invoke(a, null) is { } one && _routeId.Invoke(b, null) is { } other
        && _sameId.Invoke(one, new[] { other }) is true;

    /// <summary>Opens a page in the browser <paramref name="from"/> is in,
    /// the way the game's buttons do. <paramref name="data"/> is part of the
    /// address, so Back returns to each one.</summary>
    public void Open(object from, object route, string key, string data)
    {
        var address = _newAddress.Invoke(new[] { Game.ArrayOf(_newAddress.GetParameters()[0].ParameterType, route) });
        Put(_addressData.Invoke(address, null)!, key, _toObject.Invoke(null, new object[] { data })!);
        _goTo.Invoke(null, new[] { Go(from), address, false });
    }

    /// <summary>The data a page was opened with; null when the browser it is
    /// in shows another page.</summary>
    public string? OpenedWith(object page, object route, string key)
    {
        if (AddressData(page, route) is not { } data) return null;
        if (!Has(data, key)) return "";
        // As the plain object it's stored as, ToString would give its type.
        return Game.Method(data, "get_Item")!.Invoke(data, new object[] { key }) is { } value ? Game.Text(value) : "";
    }

    /// <summary>Changes the data of the page on show without opening another:
    /// its place in the history keeps the new data. Safe while it's in use, as
    /// an address' hash covers only its routes. False when it didn't work.</summary>
    public bool Readdress(object page, object route, string key, string data)
    {
        if (AddressData(page, route) is not { } dictionary) return false;
        var value = _toObject.Invoke(null, new object[] { data })!;
        try { Game.Method(dictionary, "set_Item")?.Invoke(dictionary, new[] { key, value }); }
        catch (TargetInvocationException) { /* told below */ }
        return OpenedWith(page, route, key) == data;
    }

    private object? AddressData(object page, object route) =>
        _browserOf.Invoke(null, new[] { Go(page) }) is { } browser
        && _isAt.Invoke(browser, new[] { route }) is true
        && _address.Invoke(browser, null) is { } address ? _addressData.Invoke(address, null) : null;

    private object NewGuid(Guid id) => _parseGuid.Invoke(null, new object[] { id.ToString() })!;
    private object NewId(Guid id) => _newId.Invoke(new[] { NewGuid(id) });

    private static bool Has(object dictionary, object key) =>
        Game.Method(dictionary, "ContainsKey")!.Invoke(dictionary, new[] { key }) is true;

    /// <summary>Adds an entry. IL2CPP only contains the generic methods the
    /// game itself uses, and these do the same for a new key.</summary>
    private static void Put(object dictionary, object key, object value)
    {
        Exception? problem = null;
        foreach (var name in new[] { "set_Item", "Add", "TryAdd" })
            try
            {
                Game.Method(dictionary, name)?.Invoke(dictionary, new[] { key, value });
                if (Has(dictionary, key)) return;
            }
            catch (TargetInvocationException ex) { problem ??= ex.InnerException; }
        throw new InvalidOperationException("can't add to the game's dictionary: " + problem?.Message);
    }

    // ── Parts ─────────────────────────────────────────────────────────────

    public object Go(object node) => ComponentGameObject.Invoke(node, null)!;
    public string Name(object node) => _getName.Invoke(node, null) as string ?? "";
    public void Rename(object node, string name) => SetName.Invoke(Go(node), new object[] { name });
    public bool Alive(object? node) => node is not null && !IsNull(node);

    /// <summary>Whether a page is the one on show. The ones Back leads to
    /// stay active; the game only turns their canvas off.</summary>
    public bool Showing(object page) =>
        ActiveInScene.Invoke(Go(page), null) is true
        && (Part(Parent(page), _wrapperType) is not { } wrapper
            || _wrapperCanvas.Invoke(wrapper, null) is not { } canvas || IsNull(canvas)
            || _isOn.Invoke(canvas, null) is true);

    public void Show(object node, bool show)
    {
        var o = Go(node);
        if (_activeSelf.Invoke(o, null) is bool now && now != show) SetActive.Invoke(o, new object[] { show });
    }

    public IEnumerable<object> Children(object node)
    {
        var count = (int)_childCount.Invoke(node, null)!;
        for (var i = 0; i < count; i++) yield return _child.Invoke(node, new object[] { i })!;
    }

    /// <summary>A part by name, at any depth; "a/b" is b somewhere in a.</summary>
    public object? TryFind(object node, string path)
    {
        object? at = node;
        foreach (var name in path.Split('/')) at = at is null ? null : Below(at, name);
        return at;

        object? Below(object from, string name)
        {
            foreach (var child in Children(from))
                if (Name(child) == name) return child;
                else if (Below(child, name) is { } found) return found;
            return null;
        }
    }

    public object Find(object node, string path) =>
        TryFind(node, path) ?? throw new MissingMemberException($"'{path}' isn't in '{Name(node)}'");

    public object? Part(object node, Type type) =>
        ComponentOf(Go(node), type) is { } c ? As(c, type) : null;

    private object? ComponentOf(object gameObject, Type type) =>
        GetComponent.Invoke(gameObject, new[] { TypeOf(type) }) is { } c && !IsNull(c) ? c : null;

    protected object PartBelow(object node, Type type) =>
        PartsBelow(node, type).FirstOrDefault() ?? throw new MissingMemberException($"no {type.Name} in '{Name(node)}'");

    protected IEnumerable<object> PartsBelow(object node, Type type)
    {
        var found = _componentsIn.Invoke(Go(node), new[] { TypeOf(type), true });
        for (var i = 0; i < Count(found); i++)
            if (Item(found, i) is { } c) yield return As(c, type); // null: a script this build lacks
    }

    protected object AddPart(object node, Type type) =>
        Part(node, type) ?? As(_addComponent.Invoke(Go(node), new[] { TypeOf(type) })
                               ?? throw new InvalidOperationException($"'{Name(node)}' can't have a {type.Name}"), type);

    private object TypeOf(Type type) => _il2CppTypes.TryGetValue(type, out var t) ? t : _il2CppTypes[type] = Il2CppTypeOf(type);

    /// <summary>A copy of a part without its ties to the game's data, not
    /// shown yet. <paramref name="without"/> names more scripts to leave
    /// out; ties inside <paramref name="keep"/> stay.</summary>
    public object Copy(object node, object parent, string name, string? keep = null, params string[] without)
    {
        // Nothing wakes up under an inactive parent, so the scripts we take
        // off never got to connect to anything.
        if (!Alive(_workbench)) _workbench = Shelf("DorkNet watch workbench");
        var copy = As(_instantiate.Invoke(null, new[] { Go(node), _workbench, false })!, _gameObjectType);
        var made = GameObjectTransform.Invoke(copy, null)!;
        SetName.Invoke(copy, new object[] { name });
        SetActive.Invoke(copy, new object[] { false });
        var kept = keep is null ? new HashSet<IntPtr>() : PartsBelow(Find(made, keep), _behaviourType).Select(Pointer).ToHashSet();
        foreach (var script in PartsBelow(made, _behaviourType).Reverse().ToList()) // a script goes before the one it needs
        {
            if (kept.Contains(Pointer(script))) continue;
            var type = _typeName.Invoke(_il2CppType.Invoke(script, null), null) as string ?? "";
            if (type.EndsWith("ModelController", StringComparison.Ordinal) && !Harmless.Contains(type)
                || type == "LocalizationGroup" || without.Contains(type))
                _destroyNow.Invoke(null, new[] { script });
        }
        // A text with a place in the game's translations gets that one again
        // each time it shows, whatever we set.
        foreach (var text in PartsBelow(made, _screenTextType)) _translateFrom.Invoke(text, new object?[] { null });
        _setParent.Invoke(made, new[] { parent, false });
        return made;
    }

    /// <summary>Another one of something made here, not shown yet.</summary>
    public object Duplicate(object node, object parent) =>
        GameObjectTransform.Invoke(As(_instantiate.Invoke(null, new[] { Go(node), parent, false })!, _gameObjectType), null)!;

    public object NewNode(object parent, string name)
    {
        var o = _newObject.Invoke(new object[] { name });
        _addComponent.Invoke(o, new[] { TypeOf(_rectType) });
        var node = GameObjectTransform.Invoke(o, null)!;
        _setParent.Invoke(node, new[] { parent, false });
        SetLayer.Invoke(o, new[] { GetLayer.Invoke(Go(parent), null) });
        return node;
    }

    public void Remove(object node) => Destroy.Invoke(null, new[] { Go(node) });

    public object Parent(object node) => _parent.Invoke(node, null)!;

    /// <summary>Puts a node in front of another in the same row.</summary>
    public void PlaceBefore(object node, object other) => _setIndex.Invoke(node, new[] { _index.Invoke(other, null) });

    /// <summary>Draws a node over the others next to it.</summary>
    public void ToFront(object node) => _setIndex.Invoke(node, new object[] { (int)_childCount.Invoke(Parent(node), null)! - 1 });

    /// <summary>One of the game's prefabs, to copy from. Null while it loads.</summary>
    public object? Prefab(string guid)
    {
        if (!_shelves.TryGetValue(guid, out var shelf) || IsNull(shelf))
        {
            _shelves[guid] = shelf = Shelf("DorkNet watch part");
            _loadAgain.Remove(guid);
        }
        if (Children(shelf).FirstOrDefault() is { } part) return part;
        // Again now and then, should it fail. A second copy would do no harm.
        var now = Plex.Now(this);
        if (now < _loadAgain.GetValueOrDefault(guid)) return null;
        _loadAgain[guid] = now + LoadAgainSeconds;
        _load.Invoke(null, new[] { _toObject.Invoke(null, new object[] { guid }), shelf, false, true });
        return Children(shelf).FirstOrDefault();
    }

    private object Shelf(string name)
    {
        var o = _newObject.Invoke(new object[] { name });
        SetActive.Invoke(o, new object[] { false });
        _dontDestroy.Invoke(null, new[] { o });
        return GameObjectTransform.Invoke(o, null)!;
    }

    // ── What parts look like and do ───────────────────────────────────────

    public void Text(object node, string text)
    {
        var label = PartBelow(node, _textType);
        (text, var rightToLeft) = InDrawingOrder(text);
        if (_getText.Invoke(label, null) as string == text) return;
        AddFonts(text);
        _rightToLeft.Invoke(label, new object[] { rightToLeft });
        _setText.Invoke(label, new object[] { text });
    }

    private readonly HashSet<string> _fontsAdded = new();

    /// <summary>The game's fonts have few letters beyond Latin and Cyrillic
    /// ones; lets it fall back to the system's font for the others.</summary>
    private void AddFonts(string text)
    {
        foreach (var (from, to, file) in Game.Fonts)
        {
            if (_fontsAdded.Contains(file) || !text.Any(c => c >= from && c <= to)) continue;
            _fontsAdded.Add(file);
            var path = Path.Combine(Game.FontFolder, file);
            if (!File.Exists(path)) continue;
            try
            {
                var fallbacks = _spareFonts.Invoke(null, null)!;
                var font = _newFontAsset.Invoke(null, new[] { _newFont.Invoke(new object[] { path }) })!;
                NoTaller(font);
                Game.Method(fallbacks, "Add")!.Invoke(fallbacks, new[] { font });
            }
            catch (Exception ex) { Mod.Log.Warning($"[watch] can't use {file}: {(ex.InnerException ?? ex).Message}"); }
        }
    }

    /// <summary>Makes a font's lines no higher than those of the game's own,
    /// Roboto. Where a text ends in "…" when it doesn't fit, one that is too
    /// high for its box isn't drawn at all, and the game's boxes just fit
    /// Roboto: a card's title has 40 units for 37.5, and Segoe UI takes 42.6.
    /// This only counts for the layout; the letters stay as they are.</summary>
    private void NoTaller(object font)
    {
        const float ascent = 1900 / 2048f, descent = -500 / 2048f;
        var face = _fontFace.Invoke(font, null)!; // a copy, so it has to go back
        var size = Convert.ToSingle(_facePoints.Invoke(face, null));
        _setAscent.Invoke(face, new object[] { Math.Min((float)_ascent.Invoke(face, null)!, ascent * size) });
        _setDescent.Invoke(face, new object[] { Math.Max((float)_descent.Invoke(face, null)!, descent * size) });
        _setLineHeight.Invoke(face, new object[] { Math.Min((float)_lineHeight.Invoke(face, null)!, (ascent - descent) * size) });
        _setFontFace.Invoke(font, new[] { face });
    }

    /// <summary>The game draws a text in one direction only: right to left if
    /// it starts that way. What reads the other way is turned around.</summary>
    internal static (string Text, bool RightToLeft) InDrawingOrder(string text)
    {
        if (!text.Any(IsRightToLeft)) return (text, false);
        var rightToLeft = IsRightToLeft(text.FirstOrDefault(char.IsLetter));
        bool Against(char c) => rightToLeft ? char.IsLetterOrDigit(c) && !IsRightToLeft(c) : IsRightToLeft(c);
        bool Along(char c) => char.IsLetterOrDigit(c) && !Against(c);
        static bool EndsLine(char c) => c is '\n' or '\r' or '\v' or '\u2028' or '\u2029'; // the lines keep their order
        // Whole signs: a letter keeps its accents and an emoji its halves.
        var signs = new List<string>();
        for (var all = StringInfo.GetTextElementEnumerator(text); all.MoveNext();) signs.Add(all.GetTextElement());
        static string Mirror(string sign) => sign.Length == 1 ? Mirrored(sign[0]).ToString() : sign;
        var drawn = new StringBuilder();
        for (var i = 0; i < signs.Count;)
        {
            if (!Against(signs[i][0]))
            {
                drawn.Append(rightToLeft ? Mirror(signs[i]) : signs[i]);
                i++;
                continue;
            }
            var end = i; // of the last such letter before one of the text's own direction
            for (var at = i; at < signs.Count && !Along(signs[at][0]) && !EndsLine(signs[at][0]); at++)
                if (Against(signs[at][0])) end = at;
            for (var at = end; at >= i; at--) drawn.Append(rightToLeft ? signs[at] : Mirror(signs[at]));
            i = end + 1;
        }
        return (drawn.ToString(), rightToLeft);
    }

    private static bool IsRightToLeft(char c) =>
        c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';

    private static char Mirrored(char c) => c switch
    {
        '(' => ')', ')' => '(', '[' => ']', ']' => '[', '<' => '>', '>' => '<', _ => c,
    };

    /// <summary>One line, or as many as fit; "…" where it's cut off.</summary>
    public void TextFit(object node, bool wrap)
    {
        const int ellipsis = 1;
        var label = PartBelow(node, _textType);
        _wrap.Invoke(label, new object[] { wrap });
        _overflow.Invoke(label, new[] { Value(_overflow, ellipsis) });
        if (!wrap) AnyHeight(node);
    }

    /// <summary>Keeps a label's text within its box again, after
    /// <see cref="AnyHeight"/>.</summary>
    public void OwnHeight(object node) =>
        _margin.Invoke(PartBelow(node, _textType), new[] { _newVector4.Invoke(new object[] { 0f, 0f, 0f, 0f }) });

    /// <summary>Lets a label of one line draw letters higher than its box. The
    /// game leaves out a text that doesn't fit its box, and the fonts it has
    /// for other scripts are up to a quarter higher than Roboto. The text
    /// stays where it is, and there's no room for a second line.</summary>
    public void AnyHeight(object node)
    {
        const int top = 256, bottom = 1024;
        const float more = 12;
        var label = PartBelow(node, _textType);
        var upright = Convert.ToInt32(_upright.Invoke(label, null));
        // Text at the top or bottom would move with the margin on that side.
        _margin.Invoke(label, new[] { _newVector4.Invoke(new object[] { 0f, upright == top ? 0 : -more, 0f, upright == bottom ? 0 : -more }) });
    }

    public void TextSize(object node, Size size) => _labelSize.Invoke(PartBelow(node, _labelType), new[] { Value(_labelSize, (int)size) });

    /// <summary>The same for a button, which sizes its text itself.</summary>
    public void ButtonTextSize(object chip, Size size) => _toggleSize.Invoke(PartBelow(chip, _toggleType), new[] { Value(_toggleSize, (int)size) });

    public void Selected(object node, bool selected) => _setToggle.Invoke(PartBelow(node, _toggleType), new object[] { selected });
    public virtual void Usable(object node, bool usable) => _interactable.Invoke(PartBelow(node, _buttonType), new object[] { usable });

    /// <summary>A button chip as wide as asked, not as its text.</summary>
    public void WideChip(object chip, float width, float height)
    {
        Wants(chip, width, height, stretchX: 0, stretchY: 0);
        var inside = Find(chip, "Background");
        Wants(inside, stretchX: 1, stretchY: 1);
        Middle(inside);
    }

    /// <summary>What a row or column holds goes to its middle.</summary>
    private void Middle(object node)
    {
        const int middleCenter = 4;
        _alignment.Invoke(Part(node, _groupType), new[] { Value(_alignment, middleCenter) });
    }

    public virtual void Click(object node, Action done)
    {
        var click = _newClick.Invoke(null);
        _addClick.Invoke(click, new[] { _toAction.Invoke(null, new object[] { done }) });
        _setClick.Invoke(PartBelow(node, _buttonType), new[] { click });
    }

    /// <summary>Prepares a copy of the game's slider, not shown yet: any
    /// place from 0 to 1, and without the number field that goes with it.</summary>
    public virtual object Slider(object node)
    {
        var slider = PartBelow(node, _gameSliderType);
        foreach (var link in _sliderLinks) link.Invoke(slider, new object?[] { null });
        _wholeSteps.Invoke(slider, new object[] { false });
        _slideFrom.Invoke(slider, new object[] { 0f });
        _slideUpTo.Invoke(slider, new object[] { 1f });
        return slider;
    }

    public float SlidTo(object slider) => (float)_slidTo.Invoke(slider, null)!;
    public void SlideTo(object slider, float value) => _slideTo.Invoke(slider, new object[] { value });
    public virtual bool Held(object slider) => _held.Invoke(slider, null) is true;
    public void SliderUsable(object slider, bool usable) => _interactable.Invoke(slider, new object[] { usable });

    public object Field(object node)
    {
        // The VR keyboard drops every letter past the limit, and takes the
        // usual 0 for "none" literally.
        const int limit = 200; // an address can be long
        var field = PartBelow(node, _fieldType);
        _fieldLimit.Invoke(field, new object[] { limit });
        _setFieldText.Invoke(field, new object[] { "" });
        return field;
    }

    /// <summary>What an empty field says.</summary>
    public void FieldHint(object field, string hint)
    {
        if (_fieldHint.Invoke(field, null) is { } placeholder) _setText.Invoke(As(placeholder, _textType), new object[] { hint });
    }

    /// <summary>How many letters fit in; the usual is enough for an address.</summary>
    public void FieldLimit(object field, int letters) => _fieldLimit.Invoke(field, new object[] { letters });

    public string FieldText(object field) => _fieldText.Invoke(field, null) as string ?? "";
    public void SetFieldText(object field, string text) => _setFieldText.Invoke(field, new object[] { text });

    public void Icon(object node, object sprite) => _setSprite.Invoke(PartBelow(node, _imageType), new[] { sprite });

    /// <summary>A white picture of the given coverage, one byte per pixel
    /// from the bottom left; themes tint it.</summary>
    public object NewIcon(byte[] coverage, int size)
    {
        const int rgba32 = 4;
        var pixels = new byte[coverage.Length * 4];
        for (var i = 0; i < coverage.Length; i++)
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (255, 255, 255, coverage[i]);
        var texture = NewTexture.Invoke(new[] { size, size, Enum.ToObject(TextureFormat, rgba32), false });
        _loadPixels.Invoke(texture, new object[] { Game.Bytes(pixels) });
        _upload.Invoke(texture, null);
        return NewSprite(texture, size);
    }

    /// <summary>A square texture to show in the game's images, for good.</summary>
    protected object NewSprite(object texture, int size)
    {
        Keep(texture);
        var sprite = _newSprite.Invoke(null, new[] { texture, _newRect.Invoke(new object[] { 0f, 0f, (float)size, (float)size }), V2(new(0.5f)) })!;
        Keep(sprite);
        return sprite;
    }

    /// <summary>Keeps a picture or palette made here in memory. The game
    /// unloads those no object of its own uses, for example when the player
    /// switches accounts; DontDestroyOnLoad doesn't stop that.</summary>
    protected void Keep(object asset)
    {
        const int dontUnloadUnusedAsset = 32;
        _setHideFlags.Invoke(asset, new[] { Value(_setHideFlags, dontUnloadUnusedAsset) });
    }

    /// <summary>Shows a JPEG or PNG in one of the game's picture frames;
    /// returns its texture, which the caller destroys.</summary>
    public virtual object Picture(object node, byte[] image)
    {
        var texture = Decode(image);
        _showPicture.Invoke(PartBelow(node, _pictureType), new[] { texture });
        return texture;
    }

    /// <summary>Whether the last picture was one. If not, the engine makes a
    /// red question mark of it.</summary>
    public bool CanRead { get; private set; } = true;

    protected object Decode(byte[] image)
    {
        const int rgb24 = 3;
        var texture = NewTexture.Invoke(new[] { 2, 2, Enum.ToObject(TextureFormat, rgb24), false });
        CanRead = LoadImage.Invoke(null, new[] { texture, Game.Bytes(image) }) is not false;
        return texture;
    }

    /// <summary>Back to the frame's own pattern.</summary>
    public void NoPicture(object node)
    {
        var frame = PartBelow(node, _pictureType);
        _setTexture.Invoke(frame, new object?[] { null });
        _setGraphicColor.Invoke(frame, new[] { NewColor.Invoke(new object[] { 1f, 1f, 1f, 0f }) });
    }

    // ── Layout ────────────────────────────────────────────────────────────

    /// <summary>Anchors (0 to 1, from the bottom left of the parent), then
    /// position and size relative to them.</summary>
    public void Place(object node, Vector2 min, Vector2 max, Vector2 pivot, Vector2 position, Vector2 size)
    {
        var rect = As(node, _rectType);
        _anchorMin.Invoke(rect, new[] { V2(min) });
        _anchorMax.Invoke(rect, new[] { V2(max) });
        _pivot.Invoke(rect, new[] { V2(pivot) });
        _anchored.Invoke(rect, new[] { V2(position) });
        _sizeDelta.Invoke(rect, new[] { V2(size) });
    }

    /// <summary>Fills the parent, less a margin on each side.</summary>
    public void Fill(object node, float left = 0, float right = 0, float top = 0, float bottom = 0) =>
        Place(node, new(0), new(1), new(0.5f), new((left - right) / 2, (bottom - top) / 2), new(-left - right, -top - bottom));

    public (float Width, float Height) SizeOf(object node)
    {
        var rect = _rect.Invoke(As(node, _rectType), null)!;
        return ((float)_rectWidth.Invoke(rect, null)!, (float)_rectHeight.Invoke(rect, null)!);
    }

    public Vector2 PositionOf(object node)
    {
        var v = _getAnchored.Invoke(As(node, _rectType), null)!;
        return new((float)_x2.GetValue(v)!, (float)_y2.GetValue(v)!);
    }

    public void Resize(object node, Vector2 size) => _sizeDelta.Invoke(As(node, _rectType), new[] { V2(size) });
    public void MoveTo(object node, Vector2 position) => _anchored.Invoke(As(node, _rectType), new[] { V2(position) });

    /// <summary>What a node asks of the row or column it is in; -1 leaves
    /// that to its contents.</summary>
    public void Wants(object node, float width = -1, float height = -1, float stretchX = -1, float stretchY = -1)
    {
        var element = AddPart(node, _elementType);
        foreach (var set in new[] { _minWidth, _preferredWidth }) set.Invoke(element, new object[] { width });
        foreach (var set in new[] { _minHeight, _preferredHeight }) set.Invoke(element, new object[] { height });
        _flexibleWidth.Invoke(element, new object[] { stretchX });
        _flexibleHeight.Invoke(element, new object[] { stretchY });
    }

    public void AtLeast(object node, float width) => _minWidth.Invoke(AddPart(node, _elementType), new object[] { width });

    public void Row(object node, float spacing) => Line(AddPart(node, _rowType), spacing);
    public void Column(object node, float spacing) => Line(AddPart(node, _columnType), spacing);

    private void Line(object group, float spacing)
    {
        _spacing.Invoke(group, new object[] { spacing });
        _controlWidth.Invoke(group, new object[] { true });
        _controlHeight.Invoke(group, new object[] { true });
        _expandWidth.Invoke(group, new object[] { false });
        _expandHeight.Invoke(group, new object[] { false });
        _alignment.Invoke(group, new[] { Value(_alignment, 0) });
    }

    /// <summary>Room around what a row or column holds.</summary>
    public void Pad(object node, int left, int right, int top, int bottom) =>
        _padding.Invoke(Part(node, _groupType), new[] { _newPadding.Invoke(new object[] { left, right, top, bottom }) });

    /// <summary>Lets a node be as wide, or as high, as its contents.</summary>
    public void Fit(object node, bool width)
    {
        const int preferred = 2;
        var set = width ? _fitWidth : _fitHeight;
        set.Invoke(AddPart(node, _fitterType), new[] { Value(set, preferred) });
    }

    /// <summary>Scrolls <paramref name="content"/> behind
    /// <paramref name="view"/>. The game's scroll bars find this by
    /// themselves when they wake up.</summary>
    public void Scroll(object node, object view, object content, bool horizontal)
    {
        const int elastic = 1;
        var scroll = AddPart(node, _scrollType);
        _scrollView.Invoke(scroll, new[] { As(view, _rectType) });
        _scrollContent.Invoke(scroll, new[] { As(content, _rectType) });
        _scrollX.Invoke(scroll, new object[] { horizontal });
        _scrollY.Invoke(scroll, new object[] { !horizontal });
        // As on the game's own pages.
        _scrollMode.Invoke(scroll, new[] { Value(_scrollMode, elastic) });
        _scrollSpeed.Invoke(scroll, new object[] { 1f });
    }

    private object V2(Vector2 v) => _newVector2.Invoke(new object[] { v.X, v.Y });
    protected static object Value(MethodInfo setter, int value) => Enum.ToObject(ParameterType(setter), value);
    public static bool Same(object a, object b) => Pointer(a) == Pointer(b);
    private static IntPtr Pointer(object o) => Game.Pointer(o);
}

// What the video code needs from Il2CppInterop, in one place: the Quest build
// compiles the same video code with its own version of this file.
using System;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace DorkNet.ClientMod;

internal static class Game
{
    public static IntPtr Pointer(object o) => ((Il2CppObjectBase)o).Pointer;

    /// <summary>The same object seen as a more specific wrapper type.</summary>
    public static object As(object o, Type type) => type.IsInstanceOfType(o) ? o : Activator.CreateInstance(type, Pointer(o))!;

    /// <summary>The game's own System.Type for a type.</summary>
    public static object TypeOf(Type type)
    {
        foreach (var m in typeof(Il2CppType).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            var ps = m.GetParameters();
            if (m.Name != "From" || m.IsGenericMethodDefinition || ps.Length != 1 || ps[0].ParameterType != typeof(Type)) continue;
            if (m.Invoke(null, new object[] { type }) is { } found) return found;
        }
        throw new InvalidOperationException($"no il2cpp type for {type.Name}");
    }

    /// <summary>A method of whatever this object is.</summary>
    public static MethodInfo? Method(object on, string name) => on.GetType().GetMethod(name);

    /// <summary>What a coroutine or lambda of the game belongs to.</summary>
    public static object? Outer(object inner) => inner.GetType().GetProperty("__4__this")?.GetValue(inner);

    /// <summary>A string the game keeps as a plain object.</summary>
    public static string Text(object o) => IL2CPP.Il2CppStringToManaged(Pointer(o)) ?? "";

    public static int Count(object array) => array.GetType().GetProperty("Length")?.GetValue(array) as int? ?? 0;

    public static object? Item(object array, int i) =>
        array.GetType().GetMethod("get_Item", new[] { typeof(int) })?.Invoke(array, new object[] { i });

    public static object ArrayOf(Type arrayType, object item)
    {
        var array = Activator.CreateInstance(arrayType, 1L)!;
        array.GetType().GetMethod("set_Item", new[] { typeof(int), item.GetType() })!.Invoke(array, new[] { 0, item });
        return array;
    }

    public static object Bytes(byte[] bytes) => new Il2CppStructArray<byte>(bytes);

    /// <summary>The first bytes of one of the game's arrays.</summary>
    public static byte[] Bytes(object array, int length)
    {
        var from = (Il2CppStructArray<byte>)array;
        var bytes = new byte[Math.Clamp(length, 0, from.Length)];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = from[i];
        return bytes;
    }

    // Windows has the letters the game's fonts lack.
    public static string FontFolder => Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    public static readonly (char From, char To, string File)[] Fonts =
    {
        ('\u0370', '\u08FF', "segoeui.ttf"), ('\uFB1D', '\uFDFF', "segoeui.ttf"), ('\uFE70', '\uFEFC', "segoeui.ttf"),
        ('\u0E00', '\u0E7F', "LeelawUI.ttf"),
        ('\u1100', '\u11FF', "malgun.ttf"), ('\uAC00', '\uD7AF', "malgun.ttf"),
        ('\u3000', '\u30FF', "YuGothM.ttc"), ('\u3400', '\u9FFF', "YuGothM.ttc"), ('\u3400', '\u9FFF', "msyh.ttc"),
        ('\uFF00', '\uFFEF', "YuGothM.ttc"),
    };
}

using System;
using System.IO;
using System.Runtime.InteropServices;
using static DorkNet.ClientMod.Il2Cpp;

namespace DorkNet.ClientMod;

/// <summary>What the video code needs from the game's runtime; the PC mod has
/// its own version of this.</summary>
internal static unsafe class Game
{
    public static IntPtr Pointer(object o) => ((GameObject)o).Pointer;

    /// <summary>Our objects have no wrapper type to change.</summary>
    public static object As(object o, Type _) => o;

    /// <summary>The game's own System.Type for a type.</summary>
    public static object TypeOf(Type type) => GameObject.Of(il2cpp_type_get_object(il2cpp_class_get_type(type.Class)))!;

    /// <summary>A method of whatever this object is.</summary>
    public static MethodInfo? Method(object on, string name) => Type.Of(il2cpp_object_get_class(Pointer(on))).GetMethod(name);

    /// <summary>What a coroutine or lambda of the game belongs to.</summary>
    public static object? Outer(object inner) => Type.Of(il2cpp_object_get_class(Pointer(inner))).GetField("<>4__this")?.GetValue(inner);

    /// <summary>A string the game keeps as a plain object.</summary>
    public static string Text(object o) => ReadString(Pointer(o));

    public static int Count(object array) => (int)il2cpp_array_length(Pointer(array));

    /// <summary>From an array of objects.</summary>
    public static object? Item(object array, int i) =>
        i >= 0 && i < Count(array) ? GameObject.Of(((IntPtr*)Elements(Pointer(array)))[i]) : throw new IndexOutOfRangeException();

    public static object ArrayOf(Type arrayType, object item)
    {
        var array = GameObject.Of(il2cpp_array_new(il2cpp_class_get_element_class(arrayType.Class), 1))!;
        // The game's collector scans everything, so a plain write will do.
        *(IntPtr*)Elements(array.Pointer) = Pointer(item);
        return array;
    }

    public static object Bytes(byte[] bytes)
    {
        var array = GameObject.Of(il2cpp_array_new(Type.Find("System.Byte")!.Class, (nuint)bytes.Length))!;
        Marshal.Copy(bytes, 0, (IntPtr)Elements(array.Pointer), bytes.Length);
        return array;
    }

    /// <summary>The first bytes of one of the game's arrays.</summary>
    public static byte[] Bytes(object array, int length)
    {
        var bytes = new byte[Math.Clamp(length, 0, Count(array))];
        Marshal.Copy((IntPtr)Elements(Pointer(array)), bytes, 0, bytes.Length);
        return bytes;
    }

    // Android's, for letters the game's fonts lack. Their files are called
    // -Regular or -VF, depending on the Android version.
    public static string FontFolder => "/system/fonts";
    public static readonly (char From, char To, string File)[] Fonts =
    {
        ('\u0370', '\u03FF', Font("Roboto")),
        ('\u0590', '\u05FF', Font("NotoSansHebrew")), ('\uFB1D', '\uFB4F', Font("NotoSansHebrew")),
        ('\u0600', '\u08FF', Font("NotoNaskhArabic")), ('\uFB50', '\uFDFF', Font("NotoNaskhArabic")), ('\uFE70', '\uFEFC', Font("NotoNaskhArabic")),
        ('\u0E00', '\u0E7F', Font("NotoSansThai")),
        ('\u1100', '\u11FF', Font("NotoSansCJK")), ('\u3000', '\u9FFF', Font("NotoSansCJK")),
        ('\uAC00', '\uD7AF', Font("NotoSansCJK")), ('\uFF00', '\uFFEF', Font("NotoSansCJK")),
    };

    private static string Font(string family)
    {
        foreach (var end in new[] { "-Regular.ttf", "-Regular.ttc", "-VF.ttf" })
            if (File.Exists(Path.Combine(FontFolder, family + end))) return family + end;
        return family;
    }
}

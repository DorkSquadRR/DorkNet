using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DorkNet.ClientMod;

/// <summary>The functions IL2CPP exports from the game's library.</summary>
internal static unsafe partial class Il2Cpp
{
    private const string Lib = "il2cpp";
    private static readonly ConcurrentDictionary<string, IntPtr> Loaded = new();

    /// <summary>Uses the game's library, which is loaded already.</summary>
    public static void Load(IntPtr library)
    {
        Use(Lib, library);
        NativeLibrary.SetDllImportResolver(typeof(Il2Cpp).Assembly, (name, _, _) => Loaded.GetValueOrDefault(name));
    }

    /// <summary>Has our calls to a library go to one that's loaded.</summary>
    public static void Use(string name, IntPtr library) => Loaded[name] = library;

    [LibraryImport(Lib)] public static partial IntPtr il2cpp_domain_get();
    [LibraryImport(Lib)] public static partial IntPtr* il2cpp_domain_get_assemblies(IntPtr domain, out nuint count);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_assembly_get_image(IntPtr assembly);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial IntPtr il2cpp_class_from_name(IntPtr image, string space, string name);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_from_type(IntPtr type);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_name(IntPtr type);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_parent(IntPtr type);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_nested_types(IntPtr type, ref IntPtr at);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_methods(IntPtr type, ref IntPtr at);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_fields(IntPtr type, ref IntPtr at);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_type(IntPtr type);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_class_get_element_class(IntPtr type);
    [LibraryImport(Lib)] public static partial int il2cpp_class_get_rank(IntPtr type);
    [LibraryImport(Lib)] public static partial byte il2cpp_class_is_valuetype(IntPtr type);
    [LibraryImport(Lib)] public static partial byte il2cpp_class_is_enum(IntPtr type);
    [LibraryImport(Lib)] public static partial void il2cpp_runtime_class_init(IntPtr type);

    [LibraryImport(Lib)] public static partial int il2cpp_type_get_type(IntPtr type);
    [LibraryImport(Lib)] public static partial byte il2cpp_type_is_byref(IntPtr type);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_type_get_object(IntPtr type);

    [LibraryImport(Lib)] public static partial IntPtr il2cpp_method_get_name(IntPtr method);
    [LibraryImport(Lib)] public static partial uint il2cpp_method_get_param_count(IntPtr method);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_method_get_param(IntPtr method, uint index);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_method_get_return_type(IntPtr method);
    [LibraryImport(Lib)] public static partial byte il2cpp_method_is_generic(IntPtr method);
    [LibraryImport(Lib)] public static partial uint il2cpp_method_get_flags(IntPtr method, IntPtr implementation);

    [LibraryImport(Lib)] public static partial IntPtr il2cpp_field_get_name(IntPtr field);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_field_get_type(IntPtr field);
    [LibraryImport(Lib)] public static partial int il2cpp_field_get_flags(IntPtr field);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_field_get_value_object(IntPtr field, IntPtr on);
    [LibraryImport(Lib)] public static partial void il2cpp_field_set_value(IntPtr on, IntPtr field, void* value);
    [LibraryImport(Lib)] public static partial void il2cpp_field_static_set_value(IntPtr field, void* value);

    [LibraryImport(Lib)] public static partial IntPtr il2cpp_object_new(IntPtr type);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_object_get_class(IntPtr o);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_object_get_virtual_method(IntPtr o, IntPtr method);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_object_unbox(IntPtr o);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_runtime_invoke(IntPtr method, IntPtr on, void** arguments, out IntPtr problem);
    [LibraryImport(Lib)] public static partial void il2cpp_format_exception(IntPtr problem, byte* text, int size);

    [LibraryImport(Lib)] public static partial IntPtr il2cpp_string_new_utf16(char* text, int length);
    [LibraryImport(Lib)] public static partial int il2cpp_string_length(IntPtr text);
    [LibraryImport(Lib)] public static partial char* il2cpp_string_chars(IntPtr text);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_array_new(IntPtr element, nuint length);
    [LibraryImport(Lib)] public static partial uint il2cpp_array_length(IntPtr array);

    [LibraryImport(Lib)] public static partial uint il2cpp_gchandle_new(IntPtr o, byte pinned);
    [LibraryImport(Lib)] public static partial uint il2cpp_gchandle_new_weakref(IntPtr o, byte track);
    [LibraryImport(Lib)] public static partial IntPtr il2cpp_gchandle_get_target(uint handle);
    [LibraryImport(Lib)] public static partial void il2cpp_gchandle_free(uint handle);

    public static string Text(IntPtr utf8) => Marshal.PtrToStringUTF8(utf8) ?? "";

    public static IntPtr NewString(string text)
    {
        fixed (char* chars = text) return il2cpp_string_new_utf16(chars, text.Length);
    }

    public static string ReadString(IntPtr text) => new(il2cpp_string_chars(text), 0, il2cpp_string_length(text));

    /// <summary>What an array holds, after its type, monitor, bounds and length.</summary>
    public static byte* Elements(IntPtr array) => (byte*)array + 4 * sizeof(IntPtr);
}

/// <summary>One of the game's objects, kept alive while we refer to it.
/// Structs are here in their boxed form.</summary>
internal sealed class GameObject
{
    private static readonly ConcurrentQueue<uint> Dropped = new();
    private readonly uint _handle;

    public IntPtr Pointer { get; }

    private GameObject(IntPtr pointer) => (Pointer, _handle) = (pointer, Il2Cpp.il2cpp_gchandle_new(pointer, 0));

    public static GameObject? Of(IntPtr pointer) => pointer == IntPtr.Zero ? null : new(pointer);

    // On the garbage collector's thread, which the game doesn't know.
    ~GameObject() => Dropped.Enqueue(_handle);

    /// <summary>Lets go of what we no longer refer to; on the main thread.</summary>
    public static void Sweep()
    {
        while (Dropped.TryDequeue(out var handle)) Il2Cpp.il2cpp_gchandle_free(handle);
    }
}

// Type, MethodInfo and the like for the game's code, with the parts of
// System.Reflection the video code uses. The PC mod gets these from the
// assemblies Il2CppInterop generates; being in this namespace, they take the
// place of the ones from System here. Names are Il2CppInterop's where those
// differ from the game's: arrays, and fields as get_ and set_ methods.
//
// Calls go through il2cpp_runtime_invoke, so an exception in the game's code
// comes back as a TargetInvocationException.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using static DorkNet.ClientMod.Il2Cpp;

namespace DorkNet.ClientMod;

internal sealed class Type
{
    // Il2CppTypeEnum
    private const int Boolean = 2, Char = 3, SByte = 4, Byte = 5, Int16 = 6, UInt16 = 7, Int32 = 8, UInt32 = 9, Int64 = 10, UInt64 = 11,
        Single = 12, Double = 13, String = 14, Pointer = 0x18, UPointer = 0x19;

    private static readonly Dictionary<IntPtr, Type> Known = new();
    private static readonly Dictionary<string, Type?> Found = new();

    private readonly int _kind;
    private Type? _byReference;
    private List<MethodInfo>? _methods;
    private List<ConstructorInfo>? _constructors;

    public readonly IntPtr Class;
    public readonly bool IsStruct;
    public string Name { get; }

    /// <summary>A type only our own methods take.</summary>
    public static readonly Type Action = new("Action");
    private Type(string name) => Name = name;

    private Type(IntPtr type, bool byReference = false)
    {
        Class = type;
        IsStruct = il2cpp_class_is_valuetype(type) != 0;
        // An enum counts as the number it is.
        _kind = il2cpp_type_get_type(il2cpp_class_get_type(il2cpp_class_is_enum(type) != 0 ? il2cpp_class_get_element_class(type) : type));
        Name = il2cpp_class_get_rank(type) == 0 ? Il2Cpp.Text(il2cpp_class_get_name(type))
            : Of(il2cpp_class_get_element_class(type)) is { IsStruct: false } element
                ? element._kind == String ? "Il2CppStringArray" : "Il2CppReferenceArray`1"
                : "Il2CppStructArray`1";
        if (byReference) Name += "&";
    }

    public static Type Of(IntPtr type) => Known.TryGetValue(type, out var known) ? known : Known[type] = new Type(type);

    /// <summary>The type of a parameter. One by reference is passed as a value
    /// is; we'd only miss what the method writes to it.</summary>
    public static Type OfParameter(IntPtr type)
    {
        var plain = Of(il2cpp_class_from_type(type));
        return il2cpp_type_is_byref(type) == 0 ? plain : plain._byReference ??= new Type(plain.Class, true);
    }

    /// <summary>By full name, with "+" before a nested one.</summary>
    public static unsafe Type? Find(string name)
    {
        if (Found.TryGetValue(name, out var found)) return found;
        var parts = name.StartsWith("Il2CppSystem.", StringComparison.Ordinal) ? name["Il2Cpp".Length..].Split('+') : name.Split('+');
        var dot = parts[0].LastIndexOf('.');
        var (space, outer) = (dot < 0 ? "" : parts[0][..dot], parts[0][(dot + 1)..]);
        var assemblies = il2cpp_domain_get_assemblies(il2cpp_domain_get(), out var count);
        var at = IntPtr.Zero;
        for (nuint i = 0; i < count && at == IntPtr.Zero; i++) at = il2cpp_class_from_name(il2cpp_assembly_get_image(assemblies[i]), space, outer);
        foreach (var part in parts.Skip(1))
        {
            if (at == IntPtr.Zero) break;
            var (inside, step) = (at, IntPtr.Zero);
            do at = il2cpp_class_get_nested_types(inside, ref step);
            while (at != IntPtr.Zero && Il2Cpp.Text(il2cpp_class_get_name(at)) != part);
        }
        return Found[name] = at == IntPtr.Zero ? null : Of(at);
    }

    public Type? BaseType => Class != IntPtr.Zero && il2cpp_class_get_parent(Class) is var parent && parent != IntPtr.Zero ? Of(parent) : null;

    /// <summary>Always the declared ones, of any visibility.</summary>
    public IReadOnlyList<MethodInfo> GetMethods(BindingFlags _ = default)
    {
        if (_methods is not null) return _methods;
        _methods = new();
        var at = IntPtr.Zero;
        while (il2cpp_class_get_methods(Class, ref at) is var method && method != IntPtr.Zero)
            if (Il2Cpp.Text(il2cpp_method_get_name(method)) is not (".ctor" or ".cctor")) _methods.Add(new CodeMethod(this, method));
        at = IntPtr.Zero;
        while (il2cpp_class_get_fields(Class, ref at) is var field && field != IntPtr.Zero)
        {
            var info = new FieldInfo(this, field);
            foreach (var accessor in new[] { info.Getter(), info.Setter() })
                if (_methods.All(m => m.Name != accessor.Name)) _methods.Add(accessor);
        }
        _methods.AddRange(OwnMethod.For(this));
        return _methods;
    }

    public MethodInfo? GetMethod(string name)
    {
        for (var type = this; type is not null; type = type.BaseType)
            foreach (var m in type.GetMethods())
                if (m.Name == name) return m;
        return null;
    }

    public IReadOnlyList<ConstructorInfo> GetConstructors()
    {
        if (_constructors is not null) return _constructors;
        _constructors = new();
        var at = IntPtr.Zero;
        while (il2cpp_class_get_methods(Class, ref at) is var method && method != IntPtr.Zero)
            if (Il2Cpp.Text(il2cpp_method_get_name(method)) == ".ctor") _constructors.Add(new ConstructorInfo(new CodeMethod(this, method)));
        return _constructors;
    }

    public FieldInfo? GetField(string name, BindingFlags _ = default)
    {
        var at = IntPtr.Zero;
        while (il2cpp_class_get_fields(Class, ref at) is var field && field != IntPtr.Zero)
            if (Il2Cpp.Text(il2cpp_field_get_name(field)) == name) return new FieldInfo(this, field);
        return null;
    }

    /// <summary>Puts a value where the game reads it. <paramref name="space"/>
    /// is for a number; the answer is where the value starts. For an object
    /// that's the object itself.</summary>
    public unsafe void* Pass(object? value, long* space)
    {
        if (!IsStruct)
            return (void*)(value switch
            {
                null => IntPtr.Zero,
                string text => NewString(text),
                GameObject o => o.Pointer,
                _ => throw new ArgumentException($"{value.GetType().Name} given for a {Name}"),
            });
        if (value is GameObject boxed) return (void*)il2cpp_object_unbox(boxed.Pointer);
        switch (_kind)
        {
            case Boolean: *(bool*)space = (bool)value!; break;
            case Char: *(char*)space = (char)value!; break;
            case SByte or Byte: *(byte*)space = unchecked((byte)Convert.ToInt64(value)); break;
            case Int16 or UInt16: *(short*)space = unchecked((short)Convert.ToInt64(value)); break;
            case Int32 or UInt32: *(int*)space = unchecked((int)Convert.ToInt64(value)); break;
            case Int64: *space = Convert.ToInt64(value); break;
            case UInt64: *(ulong*)space = Convert.ToUInt64(value); break;
            case Single: *(float*)space = Convert.ToSingle(value); break;
            case Double: *(double*)space = Convert.ToDouble(value); break;
            case Pointer or UPointer: *(IntPtr*)space = (IntPtr)value!; break;
            default: throw new ArgumentException($"{value?.GetType().Name ?? "nothing"} given for a {Name}");
        }
        return space;
    }

    /// <summary>What the game returned as this type: numbers and strings as
    /// our own, the rest as <see cref="GameObject"/>.</summary>
    public unsafe object? Read(IntPtr o)
    {
        if (o == IntPtr.Zero) return null;
        if (!IsStruct) return _kind == String ? ReadString(o) : GameObject.Of(o);
        var at = (void*)il2cpp_object_unbox(o);
        return _kind switch
        {
            Boolean => *(bool*)at,
            Char => *(char*)at,
            SByte => *(sbyte*)at,
            Byte => *(byte*)at,
            Int16 => *(short*)at,
            UInt16 => *(ushort*)at,
            Int32 => *(int*)at,
            UInt32 => *(uint*)at,
            Int64 => *(long*)at,
            UInt64 => *(ulong*)at,
            Single => *(float*)at,
            Double => *(double*)at,
            Pointer or UPointer => *(IntPtr*)at,
            _ => GameObject.Of(o),
        };
    }

    public override string ToString() => Name;
}

internal static class Enum
{
    // Passed on as the number it is.
    public static object ToObject(Type _, int value) => value;
}

internal readonly struct ParameterInfo(Type type)
{
    public Type ParameterType { get; } = type;
}

internal abstract class MethodBase
{
    public abstract string Name { get; }
    public abstract ParameterInfo[] GetParameters();
}

internal abstract class MethodInfo : MethodBase
{
    public abstract Type ReturnType { get; }
    public virtual bool IsGenericMethodDefinition => false;
    public abstract object? Invoke(object? on, object?[]? arguments);
}

/// <summary>A method in the game's code.</summary>
internal sealed class CodeMethod : MethodInfo
{
    private const uint Static = 0x10, Virtual = 0x40;
    private readonly IntPtr _method;
    private readonly uint _flags;
    private readonly Type _declaring;
    private ParameterInfo[]? _parameters;
    private Type? _returns;

    public CodeMethod(Type declaring, IntPtr method) =>
        (_declaring, _method, _flags, Name) = (declaring, method, il2cpp_method_get_flags(method, IntPtr.Zero), Il2Cpp.Text(il2cpp_method_get_name(method)));

    public IntPtr Handle => _method;
    public override string Name { get; }
    public override bool IsGenericMethodDefinition => il2cpp_method_is_generic(_method) != 0;
    public override Type ReturnType => _returns ??= Type.Of(il2cpp_class_from_type(il2cpp_method_get_return_type(_method)));

    public override ParameterInfo[] GetParameters()
    {
        if (_parameters is not null) return _parameters;
        _parameters = new ParameterInfo[il2cpp_method_get_param_count(_method)];
        for (var i = 0; i < _parameters.Length; i++)
            _parameters[i] = new(Type.OfParameter(il2cpp_method_get_param(_method, (uint)i)));
        return _parameters;
    }

    public override object? Invoke(object? on, object?[]? arguments)
    {
        var o = (on as GameObject)?.Pointer ?? IntPtr.Zero;
        if ((_flags & Static) == 0 && o == IntPtr.Zero) throw new ArgumentException($"{_declaring}.{Name} needs an object");
        var result = Call(o, arguments);
        GC.KeepAlive(on);
        return result == IntPtr.Zero ? null : ReturnType.Read(result);
    }

    /// <summary>As a constructor.</summary>
    public GameObject New(object?[]? arguments)
    {
        var made = GameObject.Of(il2cpp_object_new(_declaring.Class))!;
        Call(made.Pointer, arguments);
        return made;
    }

    private unsafe IntPtr Call(IntPtr on, object?[]? arguments)
    {
        var parameters = GetParameters();
        if ((arguments?.Length ?? 0) != parameters.Length) throw new ArgumentException($"{_declaring}.{Name} takes {parameters.Length} arguments");
        var values = stackalloc void*[parameters.Length + 1];
        var space = stackalloc long[parameters.Length + 1];
        for (var i = 0; i < parameters.Length; i++) values[i] = parameters[i].ParameterType.Pass(arguments![i], &space[i]);
        var method = (_flags & (Static | Virtual)) == Virtual && !_declaring.IsStruct ? il2cpp_object_get_virtual_method(on, _method) : _method;
        // Generic code the game never uses isn't in it.
        if (method == IntPtr.Zero || *(IntPtr*)method == IntPtr.Zero)
            throw new TargetInvocationException(new MissingMethodException($"{_declaring}.{Name} isn't in the game's code"));
        var result = il2cpp_runtime_invoke(method, _declaring.IsStruct && (_flags & Static) == 0 ? il2cpp_object_unbox(on) : on, values, out var problem);
        GC.KeepAlive(arguments);
        if (problem != IntPtr.Zero) throw new TargetInvocationException(new InvalidOperationException(Describe(problem)));
        return result;
    }

    private static unsafe string Describe(IntPtr problem)
    {
        const int size = 512;
        var text = stackalloc byte[size];
        il2cpp_format_exception(problem, text, size);
        return Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));
    }
}

internal sealed class ConstructorInfo(CodeMethod method) : MethodBase
{
    public override string Name => method.Name;
    public override ParameterInfo[] GetParameters() => method.GetParameters();
    public object Invoke(object?[]? arguments) => method.New(arguments);
}

/// <summary>A method that only exists here, under the name it has on PC.</summary>
internal sealed class OwnMethod(string name, Type returns, Type[] parameters, Func<object?, object?[], object?> body) : MethodInfo
{
    private readonly ParameterInfo[] _parameters = parameters.Select(p => new ParameterInfo(p)).ToArray();
    public override string Name => name;
    public override Type ReturnType => returns;
    public override ParameterInfo[] GetParameters() => _parameters;
    public override object? Invoke(object? on, object?[]? arguments) => body(on, arguments ?? Array.Empty<object?>());

    public static IEnumerable<OwnMethod> For(Type type)
    {
        if (type == Type.Find("System.Object"))
        {
            var getType = type.GetMethods().First(m => m.Name == "GetType");
            yield return new("GetIl2CppType", getType.ReturnType, Array.Empty<Type>(), (on, _) => getType.Invoke(on, null));
            yield return new("op_Implicit", type, new[] { Type.Find("System.String")! }, (_, a) => GameObject.Of(NewString((string)a[0]!)));
        }
        if (type == Type.Find("UnityEngine.Events.UnityAction"))
            yield return new("op_Implicit", type, new[] { Type.Action }, (_, a) => Callback.New(type, (Action)a[0]!));
    }
}

internal sealed class FieldInfo(Type declaring, IntPtr handle)
{
    private const int Static = 0x10;
    private readonly bool _static = (il2cpp_field_get_flags(handle) & Static) != 0;
    private Type? _type;

    private Type FieldType => _type ??= Type.Of(il2cpp_class_from_type(il2cpp_field_get_type(handle)));

    public object? GetValue(object? on)
    {
        if (_static) il2cpp_runtime_class_init(declaring.Class);
        var value = il2cpp_field_get_value_object(handle, _static ? IntPtr.Zero : ((GameObject)on!).Pointer);
        GC.KeepAlive(on);
        return FieldType.Read(value);
    }

    private unsafe void SetValue(object? on, object? value)
    {
        long space = 0;
        var from = FieldType.Pass(value, &space);
        if (_static)
        {
            il2cpp_runtime_class_init(declaring.Class);
            il2cpp_field_static_set_value(handle, from);
        }
        else il2cpp_field_set_value(((GameObject)on!).Pointer, handle, from);
        GC.KeepAlive(on);
        GC.KeepAlive(value);
    }

    public MethodInfo Getter() => new OwnMethod("get_" + Il2Cpp.Text(il2cpp_field_get_name(handle)), FieldType, Array.Empty<Type>(), (on, _) => GetValue(on));

    public MethodInfo Setter() => new OwnMethod("set_" + Il2Cpp.Text(il2cpp_field_get_name(handle)), FieldType, new[] { FieldType }, (on, a) =>
    {
        SetValue(on, a[0]);
        return null;
    });
}

/// <summary>Our code as one of the game's delegates.</summary>
internal static unsafe class Callback
{
    private static readonly Dictionary<IntPtr, (uint Handle, Action Run)> Actions = new();
    private static IntPtr _method;
    private static int _made;

    public static GameObject New(Type type, Action run)
    {
        // The game calls a delegate's method with its target, and reads what
        // kind of method it is from the method's description. Ours is a copy
        // of a plain one's (private void Button.Press()) with our address.
        if (_method == IntPtr.Zero)
        {
            const int size = 128; // more than a MethodInfo takes
            var like = Type.Find("UnityEngine.UI.Button")!.GetMethods().OfType<CodeMethod>().First(m => m.Name == "Press" && m.GetParameters().Length == 0);
            _method = Marshal.AllocHGlobal(size);
            Buffer.MemoryCopy((void*)like.Handle, (void*)_method, size, size);
            *(IntPtr*)_method = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&Run;
        }
        if (++_made % 256 == 0) Forget();
        // A target of its own tells which action is meant.
        var target = GameObject.Of(il2cpp_object_new(Type.Find("System.Object")!.Class))!;
        Actions[target.Pointer] = (il2cpp_gchandle_new_weakref(target.Pointer, 0), run);
        var constructor = type.GetConstructors().First(c => c.GetParameters().Length == 2);
        return (GameObject)constructor.Invoke(new object[] { target, _method });
    }

    /// <summary>Drops the actions whose delegates are gone.</summary>
    private static void Forget()
    {
        foreach (var (target, (handle, _)) in Actions.ToList())
        {
            if (il2cpp_gchandle_get_target(handle) != IntPtr.Zero) continue;
            il2cpp_gchandle_free(handle);
            Actions.Remove(target);
        }
    }

    [UnmanagedCallersOnly]
    private static void Run(IntPtr target, IntPtr method)
    {
        try
        {
            if (Actions.TryGetValue(target, out var action)) action.Run();
        }
        catch (Exception ex) { Mod.Log.Warning($"[watch] a press failed: {ex.GetType().Name}: {ex.Message}"); }
    }
}

// Calls into the game for the old watch's menus, by the names in its code.
//
// Properties lost their names, but the methods behind them kept theirs, so
// Get(x, "AccountId") calls get_AccountId. Members are looked up once per type;
// one that is missing throws, and the menu it is in starts over.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal static class OldGame
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
    private static readonly Dictionary<(Type, string, int), MethodInfo[]> Methods = new();

    public static Type Type(string name) => Mod.ResolveType(name) ?? throw new MissingMemberException($"the game has no {name}");

    public static object? Get(object target, string property) => Call(target, "get_" + property);
    public static void Set(object target, string property, object? value) => Call(target, "set_" + property, value);
    public static object? Static(string type, string method, params object?[] args) => Invoke(Type(type), null, method, args);
    public static object? Call(object target, string method, params object?[] args) => Invoke(target.GetType(), target, method, args);

    /// <summary>A game object as another of its types, such as a base class
    /// it was handed over as.</summary>
    public static object As(object target, string type) => Game.As(target, Type(type));

    /// <summary>For something the page can do without: a mistake in it costs
    /// only itself, and is told once.</summary>
    /// <param name="what">What it is, for the log.</param>
    public static T Or<T>(string what, T otherwise, Func<T> read)
    {
        try { return read(); }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
            if (Told.Add(what)) Mod.Log.Warning($"[menus] {what}: {ex.GetType().Name}: {ex.Message}");
            return otherwise;
        }
    }

    private static readonly HashSet<string> Told = new();

    /// <summary>Puts one of the game's components on an object.</summary>
    public static object Add(object gameObject, string type) =>
        Game.As(Call(gameObject, "AddComponent", Game.TypeOf(Type(type))) ?? throw new InvalidOperationException($"nothing can have a {type}"), Type(type));

    /// <summary>The game's type for a list of these.</summary>
    public static Type ListOf(Type item, string kind = "List") => Type($"Il2CppSystem.Collections.Generic.{kind}`1").MakeGenericType(item);

    /// <summary>Numbers as a list of the game's, to hand over.</summary>
    public static object List(params int[] numbers)
    {
        var list = Activator.CreateInstance(ListOf(typeof(int)))!;
        foreach (var number in numbers) Call(list, "Add", number);
        return list;
    }

    /// <summary>What is in one of the game's lists or arrays.</summary>
    public static IEnumerable<object> Items(object? list)
    {
        if (list is null) yield break;
        var type = list.GetType();
        if (!Lists.TryGetValue(type, out var of)) Lists[type] = of = ReadBy(type);
        var count = Convert.ToInt32(of.Count.Invoke(of.Counted is null ? list : Game.As(list, of.Counted), null));
        for (var i = 0; i < count; i++)
            if (of.Item.Invoke(list, new object[] { i }) is { } one) yield return one;
    }

    private static readonly Dictionary<Type, (Type? Counted, MethodInfo Count, MethodInfo Item)> Lists = new();

    private static (Type?, MethodInfo, MethodInfo) ReadBy(Type type)
    {
        var item = type.GetMethod("get_Item", new[] { typeof(int) }) ?? throw new MissingMemberException($"{type.Name} can't be gone through");
        if ((type.GetMethod("get_Count") ?? type.GetMethod("get_Length")) is { } count) return (null, count, item);
        // A list handed over as IReadOnlyList: only its base interface counts.
        var counted = type.IsGenericType ? type.Assembly.GetType(type.Namespace + ".IReadOnlyCollection`1")?.MakeGenericType(type.GetGenericArguments()) : null;
        return (counted, counted?.GetMethod("get_Count") ?? throw new MissingMemberException($"{type.Name} can't be counted"), item);
    }

    /// <summary>A number, text or yes/no that the game keeps scrambled
    /// against cheating (ObscuredInt and so on), as it is. Anything else
    /// comes back unchanged.</summary>
    public static object? Plain(object? hidden)
    {
        if (hidden?.GetType() is not { } type || type.Namespace?.EndsWith("ObscuredTypes", StringComparison.Ordinal) is not true) return hidden;
        if (!Unhide.TryGetValue(type, out var open))
            Unhide[type] = open = type.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "AGJOPELLCGM" && m.ReturnType.Namespace == "System"
                && m.GetParameters() is { Length: 1 } p && p[0].ParameterType == type) ?? throw new MissingMethodException($"{type.Name} can't be read");
        return open.Invoke(null, new[] { hidden });
    }

    private static readonly Dictionary<Type, MethodInfo> Unhide = new();

    /// <summary>What the game calls the type of this, whatever it was handed over as.</summary>
    public static string Name(object target) => Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(Game.Pointer(target)))) ?? "";

    /// <summary>One of the game's managers, by the type the others know it
    /// as. Most are kept for the whole game, some only for a session, such as
    /// those of the limited-time events.</summary>
    public static object Service(string type)
    {
        Exception? why = null;
        foreach (var kept in new[] { "OICLHHKAKJL", "CCJKHAIKKME" })
        {
            if (Static("GOBKBBJHBCO", kept) is not { } container) continue;
            try
            {
                var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
                if (find.MakeGenericMethod(Type(type)).Invoke(container, new object?[] { null }) is { } it) return it;
            }
            catch (TargetInvocationException ex) { why = ex.InnerException; }
        }
        throw new InvalidOperationException($"the game has no {type} yet", why);
    }

    /// <summary>What a method without values answers, on a type of the game's
    /// that can't be loaded from here, such as RecRoom.LocalPlayerController.</summary>
    public static unsafe object? Unloaded(string type, string method, string answer)
    {
        var dot = type.LastIndexOf('.');
        var known = IL2CPP.GetIl2CppClass("Assembly-CSharp.dll", dot < 0 ? "" : type[..dot], type[(dot + 1)..]);
        var found = known == IntPtr.Zero ? IntPtr.Zero : IL2CPP.il2cpp_class_get_method_from_name(known, method, 0);
        if (found == IntPtr.Zero) throw new MissingMethodException($"{type}.{method}");
        IL2CPP.il2cpp_runtime_class_init(known);
        var error = IntPtr.Zero;
        var it = IL2CPP.il2cpp_runtime_invoke(found, IntPtr.Zero, null, ref error);
        if (error != IntPtr.Zero) throw new InvalidOperationException($"{type}.{method} failed");
        return it == IntPtr.Zero ? null : Activator.CreateInstance(Type(answer), it);
    }

    /// <summary>What a field holds, by its name in the game and whatever its
    /// type: the object itself, or a number and the like in a box. For what a
    /// generic type keeps, which can't be asked for safely.</summary>
    public static IntPtr Field(object target, string name)
    {
        var it = Game.Pointer(target);
        var field = IL2CPP.il2cpp_class_get_field_from_name(IL2CPP.il2cpp_object_get_class(it), name);
        return field != IntPtr.Zero ? IL2CPP.il2cpp_field_get_value_object(field, it) : throw new MissingFieldException($"{target.GetType().Name} has no {name}");
    }

    /// <summary>What such a box holds, if that is a number or a yes/no; null
    /// for an empty Nullable.</summary>
    public static object? Unboxed(IntPtr box)
    {
        if (box == IntPtr.Zero) return null;
        var type = IL2CPP.il2cpp_object_get_class(box);
        var at = IL2CPP.il2cpp_object_unbox(box);
        switch (Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(type)))
        {
            case "Int64": return Marshal.ReadInt64(at);
            case "Int32": return (long)Marshal.ReadInt32(at);
            case "Boolean": return Marshal.ReadByte(at) != 0;
            case "Nullable`1":
                return Unboxed(Inside("has_value")) is true ? Unboxed(Inside("value")) : null;
            case var other: throw new InvalidCastException($"a {other} is neither a number nor a yes/no");
        }

        IntPtr Inside(string name)
        {
            var field = IL2CPP.il2cpp_class_get_field_from_name(type, name);
            return field != IntPtr.Zero ? IL2CPP.il2cpp_field_get_value_object(field, box) : throw new MissingFieldException($"Nullable has no {name}");
        }
    }

    /// <summary>A Nullable the game handed over. It arrives as a box around
    /// its value, so the wrapper's own HasValue can't be trusted.</summary>
    public static object? Maybe(object? nullable) => nullable is null ? null : Unboxed(Game.Pointer(nullable));

    /// <summary>An empty Nullable to hand over, as the wrappers don't take null.
    /// They box one as a bare value, so its "there is one" lies behind the
    /// box, in whatever is next in memory: random when read, and harmful when
    /// written. This one lies in a box with more room than any needs.</summary>
    public static object Nothing(Type of)
    {
        var roomy = IL2CPP.il2cpp_object_new(IL2CPP.GetIl2CppClass("UnityEngine.CoreModule.dll", "UnityEngine", "Matrix4x4"));
        return Activator.CreateInstance(Type("Il2CppSystem.Nullable`1").MakeGenericType(of), roomy)!;
    }

    /// <summary>A Nullable to hand over with something in it.</summary>
    public static object Some(Type of, object value)
    {
        var made = Nothing(of);
        Set(made, "value", of.IsEnum ? Enum.ToObject(of, value) : value);
        Set(made, "has_value", true);
        return made;
    }

    /// <summary>One of the game's times, which are in UTC, on this computer's clock.</summary>
    public static DateTime? Time(object? time) =>
        time is not null && Call(time, "get_Ticks") is long and > 0 and var ticks ? new DateTime(ticks, DateTimeKind.Utc).ToLocalTime() : null;

    private static object? Invoke(Type type, object? target, string name, object?[] args)
    {
        if (!Methods.TryGetValue((type, name, args.Length), out var fits))
            Methods[(type, name, args.Length)] = fits = type.GetMethods(All)
                .Where(m => m.Name == name && m.GetParameters().Length == args.Length && !m.IsGenericMethodDefinition).ToArray();
        var method = fits.Length == 1 ? fits[0] : fits.FirstOrDefault(m => m.GetParameters().Zip(args).All(p => Takes(p.First.ParameterType, p.Second)))
            ?? throw new MissingMethodException($"{type.Name} has no {name} with {args.Length} values like these");
        var wanted = method.GetParameters();
        var given = args.Select((a, i) => Fit(wanted[i].ParameterType, a)).ToArray();
        try { return method.Invoke(method.IsStatic ? null : target, given); }
        // An empty Nullable has no box, and the wrapper fails on wrapping nothing.
        catch (TargetInvocationException ex) when (ex.InnerException is NullReferenceException && method.ReturnType.Name == "Nullable`1") { return null; }
        // Having sent something, a model puts up the new watch's "loading" box,
        // which our pages have no place for. That is the last thing it does.
        catch (TargetInvocationException ex) when (method.ReturnType == typeof(void) && OnlyTheLoadingBox(ex.InnerException)) { return null; }
    }

    private static bool OnlyTheLoadingBox(Exception? problem) => problem is Il2CppInterop.Runtime.Il2CppException
        && problem.Message.Split('\n').FirstOrDefault(line => line.StartsWith("  at ")) is { } where && where.Contains(".KPIKMOPGMIG ");

    private static bool Takes(Type wanted, object? value) =>
        value is null ? !wanted.IsValueType : wanted.IsInstanceOfType(value) || wanted.IsEnum && value is int || value is IConvertible && wanted.IsPrimitive;

    /// <summary>Numbers in the size asked for, and the game's enums from their number.</summary>
    private static object? Fit(Type wanted, object? value) =>
        value is null || wanted.IsInstanceOfType(value) ? value
        : wanted.IsEnum ? Enum.ToObject(wanted, value)
        : value is IConvertible && wanted.IsPrimitive ? Convert.ChangeType(value, wanted, System.Globalization.CultureInfo.InvariantCulture)
        : value;
}

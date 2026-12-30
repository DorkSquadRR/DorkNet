using System;
using System.Collections.Generic;
using System.Reflection;

namespace DorkNet.ClientMod;

/// <summary>The key that opens a server behind Cloudflare Access: a service
/// token, sent with every request to our own server. Cloudflare turns away
/// whoever comes without it. The key is in the config the build is made with,
/// so it is only as secret as the builds are; it says "this is our client" and
/// not who the player is.</summary>
internal static class AccessKey
{
    private const string IdHeader = "CF-Access-Client-Id", SecretHeader = "CF-Access-Client-Secret";

    private static MethodInfo? _uri, _host, _scheme, _setHeader;
    private static bool _off;

    public static bool IsSet => Mod.Cfg.AccessClientId.Length > 0 && Mod.Cfg.AccessClientSecret.Length > 0;

    /// <summary>The headers for a request to this address: none unless it goes
    /// to our own server, encrypted.</summary>
    public static IEnumerable<(string Name, string Value)> For(string? scheme, string? host)
    {
        if (!IsSet || !"https".Equals(scheme, StringComparison.OrdinalIgnoreCase) || !IsOurs(host)) yield break;
        yield return (IdHeader, Mod.Cfg.AccessClientId);
        yield return (SecretHeader, Mod.Cfg.AccessClientSecret);
    }

    private static bool IsOurs(string? host)
    {
        if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(Mod.Cfg.ServerHost)) return false;
        // "example.com", or "{service}-dev.example.com" for hyphen-style hosts.
        var ours = Mod.Cfg.ServerHost;
        const string service = "{service}";
        var at = ours.IndexOf(service, StringComparison.Ordinal);
        var ending = at < 0 ? "." + ours : ours[(at + service.Length)..];
        return ending.Length > 1 && host.EndsWith(ending, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Harmony prefix on BestHTTP.HTTPRequest.Send, which the game's
    /// API, its downloads and SignalR all use.</summary>
    public static void AddKey_Prefix(object __instance)
    {
        if (_off) return;
        try
        {
            var request = __instance.GetType();
            _uri ??= Method(request, "get_Uri");
            if (_uri.Invoke(__instance, null) is not { } uri) return;
            _host ??= Method(_uri.ReturnType, "get_Host");
            _scheme ??= Method(_uri.ReturnType, "get_Scheme");
            _setHeader ??= Method(request, "SetHeader", typeof(string), typeof(string));
            foreach (var (name, value) in For(_scheme.Invoke(uri, null) as string, _host.Invoke(uri, null) as string))
                _setHeader.Invoke(__instance, new object[] { name, value });
        }
        catch (Exception ex)
        {
            _off = true;
            Mod.Log.Warning($"[access] the key can't be sent: {(ex.InnerException ?? ex).GetType().Name}");
        }
    }

    private static MethodInfo Method(Type type, string name, params Type[] parameters) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, parameters, null) ?? throw new MissingMethodException(type.Name, name);
}

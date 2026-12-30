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
        // The live connection (SignalR) asks for its WebSocket as "wss".
        if (!IsSet || scheme?.ToLowerInvariant() is not ("https" or "wss") || !IsOurs(host)) yield break;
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
        var (start, ending) = at < 0 ? ("", "." + ours) : (ours[..at], ours[(at + service.Length)..]);
        return ending.Length > 1 && host.Length > start.Length + ending.Length
            && host.StartsWith(start, StringComparison.OrdinalIgnoreCase)
            && host.EndsWith(ending, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Harmony prefix on BestHTTP.HTTPManager.SendRequest(HTTPRequest),
    /// which every request ends up in: the game's API, its downloads, SignalR
    /// and its WebSocket.</summary>
    public static void AddKey_Prefix(object request)
    {
        if (_off) return;
        try
        {
            if (request is null) return;
            _uri ??= Method(request.GetType(), "get_Uri");
            if (_uri.Invoke(request, null) is not { } uri) return;
            _host ??= Method(_uri.ReturnType, "get_Host");
            _scheme ??= Method(_uri.ReturnType, "get_Scheme");
            _setHeader ??= Method(request.GetType(), "SetHeader", typeof(string), typeof(string));
            foreach (var (name, value) in For(_scheme.Invoke(uri, null) as string, _host.Invoke(uri, null) as string))
                _setHeader.Invoke(request, new object[] { name, value });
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

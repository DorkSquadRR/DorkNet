using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DorkNet.ClientMod;

/// <summary>Requests to the game's server with the game's own HTTP client:
/// .NET's needs OpenSSL, which Android doesn't have. It also trusts what the
/// game was told to trust. Everything here is on the main thread.</summary>
internal static class Web
{
    private const float LongestSeconds = 30;
    private const int Get = 0, Post = 2;     // BestHTTP.HTTPMethods
    private const int Finished = 3;          // BestHTTP.HTTPRequestStates; what comes after is a failure

    private static readonly List<Waiting> Open = new();
    private static Members? _m;
    private static float _now;

    private sealed record Waiting(object Request, float Until, Action<int, byte[], string?> Done);

    private sealed class Members
    {
        public readonly ConstructorInfo Uri = Constructor("Il2CppSystem.Uri", "String");
        public readonly ConstructorInfo Request = Constructor("BestHTTP.HTTPRequest", "Uri", "HTTPMethods");
        public readonly MethodInfo SetHeader = Method("SetHeader", "String", "String"), SetBody = Method("set_RawData", "Il2CppStructArray`1"),
            NoCache = Method("set_DisableCache", "Boolean"), Send = Method("Send"), State = Method("get_State"), Response = Method("get_Response"),
            Abort = Method("Abort");
        public readonly MethodInfo Status = Method("get_StatusCode", on: "BestHTTP.HTTPResponse"), Data = Method("get_Data", on: "BestHTTP.HTTPResponse");

        private static bool Matches(MethodBase m, string[] parameters) => m.GetParameters().Select(p => p.ParameterType.Name).SequenceEqual(parameters);

        private static ConstructorInfo Constructor(string type, params string[] parameters) =>
            Type.Find(type)?.GetConstructors().FirstOrDefault(c => Matches(c, parameters)) ?? throw new MissingMemberException(type, "constructor");

        private static MethodInfo Method(string name, string? one = null, string? two = null, string on = "BestHTTP.HTTPRequest") =>
            Type.Find(on)?.GetMethods().FirstOrDefault(m => m.Name == name && Matches(m, new[] { one, two }.OfType<string>().ToArray()))
            ?? throw new MissingMemberException(on, name);
    }

    /// <summary>A body makes it a POST. <paramref name="done"/> gets the
    /// status, or 0 with the problem. The token isn't used: the game adds it to
    /// every request to its server (HTTPManager.OnSendingHeaders, which is
    /// PAPLNIPKAMG.KPBOHOBOHLB), and a second one makes the request invalid.</summary>
    public static void Send(string url, string _, string? body, Action<int, byte[], string?> done)
    {
        try
        {
            var m = _m ??= new();
            var request = m.Request.Invoke(new[] { m.Uri.Invoke(new object[] { url }), body is null ? Get : Post });
            m.NoCache.Invoke(request, new object[] { true });
            if (body is not null)
            {
                m.SetHeader.Invoke(request, new object[] { "Content-Type", "application/json; charset=utf-8" });
                m.SetBody.Invoke(request, new[] { Game.Bytes(Encoding.UTF8.GetBytes(body)) });
            }
            m.Send.Invoke(request, null);
            Open.Add(new(request, _now + LongestSeconds, done));
        }
        catch (Exception ex) { done(0, Array.Empty<byte>(), (ex.InnerException ?? ex).Message); }
    }

    /// <summary>Hands out the answers that have come in.</summary>
    public static void Tick(float now)
    {
        _now = now;
        for (var i = Open.Count - 1; i >= 0; i--)
        {
            var (request, until, done) = Open[i];
            var (status, content, problem) = (0, Array.Empty<byte>(), (string?)null);
            try
            {
                var state = Convert.ToInt32(_m!.State.Invoke(request, null));
                if (state < Finished && now < until) continue;
                if (state < Finished)
                {
                    _m.Abort.Invoke(request, null);
                    problem = "no answer in time";
                }
                else if (state > Finished || _m.Response.Invoke(request, null) is not { } response) problem = $"no answer (state {state})";
                else
                {
                    status = (int)_m.Status.Invoke(response, null)!;
                    if (_m.Data.Invoke(response, null) is { } data) content = Game.Bytes(data, int.MaxValue);
                }
            }
            catch (Exception ex) { problem = (ex.InnerException ?? ex).Message; }
            Open.RemoveAt(i);
            done(status, content, problem);
        }
    }
}

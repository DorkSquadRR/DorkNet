using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DorkNet.Server.Controllers;

/// <summary>
/// Wraps an action's reply in the <c>{success, value, error}</c> envelope the
/// 2023 client reads for every room and playlist mutation, and for the calls it
/// passes to <c>ExpandRecNetResult&lt;T&gt;</c>.
///
/// <para><b>Rooms and playlists.</b> All of these calls go through one generic
/// helper, <c>NLDBPDCNNCF.BDBHCEGKGDC&lt;TResult&gt;(string opName, HTTPMethods,
/// string route, …)</c> (RVA 0x35E50A0, recnet-runtime-decomp/NLDBPDCNNCF.cs:2310;
/// called as <c>Call 0x1835E50A0</c> 47 times in
/// IsilDump/RecNet.Runtime/NLDBPDCNNCF.txt). It is the same helper, with the
/// same <c>BDBHCEGKGDC&lt;FGCPNAACHIK&gt;</c> instantiation token
/// <c>[0x1884C1948]</c>, that "clone room" uses (NLDBPDCNNCF.txt:4815-4823), and
/// clone is proven in game to need <c>{success, value, error}</c>
/// (docs/recroom-2023-room-save.md). A bare room-details body has no
/// <c>success</c>, so the helper rejects it with no message and the player sees
/// <c>Exception of type 'CEMNLBKJABA' was thrown.</c> even though the server
/// applied the change. The routes are: rooms/{0}/{accessibility,
/// allow_new_users, automute, cloning, comments, creator, description, image,
/// loadscreen, max_player_calculation_mode, min_level, modify, name,
/// promo_external, promo_images, restrictions, tags, voice_chat_encryption,
/// warning}, rooms/{0}/roles/{1}[/invite], rooms/{0}/subrooms[/{1}[/accessibility,
/// clone, maxplayers, modify, move, name, permissions, publish_save]],
/// playlists and playlists/{0}/{accessibility, description, image, levelvoting,
/// name, restrictions, rooms/{1}, tags, warning}.</para>
///
/// <para>The helper also exists without a type (RVA 0x37B6160): "delete room",
/// "delete playlist", "ban players", "unban player" and "import ban list". It
/// returns a plain Task, but its state machine
/// (NLDBPDCNNCF_NestedType_KNCGAMLFMJK.txt) still reads <c>success</c> and
/// throws the same exception when it's missing.</para>
///
/// <para><b>ExpandRecNetResult.</b> <c>BFDGEKKNAPB.PEFKBAEAOPD&lt;T&gt;</c> (RVA
/// 0x1F26CC0, recnet-runtime-decomp/BFDGEKKNAPB.cs:257; <c>Call 0x181F26CC0</c>
/// in the dump) reads a <c>MEJIHPHIACO&lt;T&gt;</c> = <c>{Success, Error,
/// Value}</c>, upper or lower case (e.g. AEGADMDIKNE.txt:243-286), and hands on
/// only <c>Value</c>. The method that sends the request is typed as the inner
/// value, which is why these look like bare answers in the dump. A bare object
/// has no <c>Success</c>, so it is a failure with a null message, and a bare
/// array doesn't parse at all. The untyped sibling of the same name is
/// <see cref="RecNetResults"/>. <c>tools/extract-client-contract.py</c> marks
/// every one of these requests, and <c>ClientWireContractTests</c> checks
/// them.</para>
///
/// <para>A 2xx object result becomes <c>{success:true, value, error:""}</c>.
/// Anything else becomes HTTP 200 <c>{success:false, value:null, error}</c>
/// with a message the client can show, because a non-2xx reply also surfaces
/// only as the message-less CEMNLBKJABA.</para>
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RecNetEnvelopeAttribute : ResultFilterAttribute
{
    /// <summary>What a 404 without a message says doesn't exist.</summary>
    public string Noun { get; init; } = "room";

    public override void OnResultExecuting(ResultExecutingContext context)
    {
        context.Result = Wrap(context.Result, Noun);
        base.OnResultExecuting(context);
    }

    public static IActionResult Wrap(IActionResult result, string noun = "room")
    {
        switch (result)
        {
            case ObjectResult obj when obj.StatusCode is null or (>= 200 and < 300):
                return IsEnvelope(obj.Value)
                    ? result
                    : Success(obj.Value);
            case ObjectResult obj:
                return Failure(ErrorText(obj.Value) ?? DefaultError(obj.StatusCode ?? 500, noun));
            case ForbidResult or ChallengeResult or UnauthorizedResult:
                return Failure(DefaultError(403, noun));
            case StatusCodeResult code when code.StatusCode is >= 200 and < 300:
                return Success(null);
            case StatusCodeResult code:
                return Failure(DefaultError(code.StatusCode, noun));
            case EmptyResult:
                return Success(null);
            default:
                return result;
        }
    }

    public static OkObjectResult Success(object? value) =>
        new(new { success = true, value, error = string.Empty });

    public static OkObjectResult Failure(string error) =>
        new(new { success = false, value = (object?)null, error });

    private static string DefaultError(int status, string noun) => status switch
    {
        400 => "That request was not valid.",
        401 or 403 => "You don't have permission to do that.",
        404 => $"That {noun} doesn't exist.",
        409 => "That name is already taken.",
        _ => "Something went wrong.",
    };

    /// <summary>The player sees this text, so an <c>error_code</c> becomes
    /// "Error code.".</summary>
    private static string? Readable(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!text.Contains('_') || !text.All(c => c is '_' or (>= 'a' and <= 'z') or (>= '0' and <= '9'))) return text;
        var words = text.Replace('_', ' ').Trim();
        return words.Length == 0 ? null : $"{char.ToUpperInvariant(words[0])}{words[1..]}.";
    }

    /// <summary>An <c>error</c>/<c>Error</c> string on the failure body, if any.</summary>
    private static string? ErrorText(object? value)
    {
        if (value is null) return null;
        if (value is string s) return Readable(s);
        try
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(value));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.Equals("error", StringComparison.OrdinalIgnoreCase)) continue;
                if (prop.Value.ValueKind == JsonValueKind.String)
                    return Readable(prop.Value.GetString());
            }
        }
        catch (NotSupportedException)
        {
        }
        return null;
    }

    private static bool IsEnvelope(object? value)
    {
        if (value is null) return false;
        var props = value.GetType().GetProperties();
        bool Has(string name) => props.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return Has("success") && Has("value") && Has("error");
    }
}

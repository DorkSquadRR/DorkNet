using DorkNet.Models.Auth;
using Microsoft.AspNetCore.Mvc;

namespace DorkNet.Server.Controllers;

/// <summary>
/// Bodies for the 2023 client's <c>RecNetResult</c> writes.
///
/// A lot of the client's fire-and-forget writes look status-only from their
/// signature (they return <c>LDGADANDBIO</c>, the untyped promise), but they
/// are not: they go through <c>BFDGEKKNAPB.PEFKBAEAOPD</c>
/// (<c>RecNet.Runtime/BFDGEKKNAPB.txt:353</c>, "ExpandRecNetResult"), which
/// deserialises the body as <c>DJMHAFPGLLN</c> = <c>{Success, Error}</c>
/// (formatter <c>RecNet.Runtime/LMCCNLLHLCJ.txt:191-218</c> registers
/// <c>Success</c>/<c>success</c> and <c>Error</c>/<c>error</c>) and then runs
/// the <c>&lt;ExpandRecNetResult&gt;b__2_0</c> lambda
/// (<c>RecNet.Runtime/BFDGEKKNAPB_NestedType___c.txt:61</c>):
/// <list type="bullet">
/// <item>body null (an empty 200 or <c>null</c> — <c>COLNKALCBOK.txt</c>
/// JIKCMNMKNPH returns default for both) → NullReferenceException, the write
/// shows "Failed to …" although the server applied it;</item>
/// <item><c>Success</c> missing/false → <c>Promise.Rejected(Error)</c>; with no
/// <c>Error</c> key that throws <c>ArgumentException: Error message cannot be
/// null</c> (seen in Player.log as an unobserved task exception).</item>
/// </list>
/// So every such endpoint must answer <c>{"success":true,"error":""}</c> on
/// success, and carry a non-null <c>error</c> on a 200 failure.
/// </summary>
public static class RecNetResults
{
    public static IActionResult Ok() =>
        new OkObjectResult(new RecNetResult { Success = true, Error = string.Empty });

    public static IActionResult Fail(string error) =>
        new OkObjectResult(new RecNetResult { Success = false, Error = error });

    /// <summary><c>PHMHCPEMABG</c> = <c>{Success, Message}</c> (reader
    /// GBPDOLJBABB): the moderation writes and the iOS payment report. A
    /// non-empty message on a failure is what the player sees.</summary>
    public static IActionResult Message(bool success = true, string message = "") =>
        new OkObjectResult(new { Success = success, Message = message });

    /// <summary><c>IPCJLCNIBEG&lt;T&gt;</c>: the same body with a
    /// <c>Value</c>, which the client unwraps itself. Its readers
    /// (ICMBGNCJMJG for String, FNDBGOGAIFL for Guid, KDAHIOHGPBN for Int64)
    /// all want the object; a method typed <c>Task&lt;String&gt;</c> over one
    /// of these does not mean a bare string on the wire.</summary>
    public static IActionResult Value<T>(T value) =>
        new OkObjectResult(new Dictionary<string, object?>
        {
            ["Success"] = true,
            ["Error"] = string.Empty,
            ["Value"] = value,
        });
}

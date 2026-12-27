using System.Globalization;
using System.Text.Json;

namespace DorkNet.Server.Services;

/// <summary>
/// Makes a message's <c>Data</c> safe for the 2023 client to read.
///
/// The client parses <c>Data</c> by message type in a post-deserialise callback
/// (<c>RecNet.Runtime/KJECOLODAFA.txt:651</c>, FKDDCNLJOLF) and catches
/// nothing. One row it cannot parse throws out of the whole
/// <c>GET api/messages/v2/get</c> read, so a single bad message empties the
/// player's inbox until the row is deleted:
/// <list type="bullet">
/// <item>2, 50, 51, 130: <c>Int32.Parse(Data)</c>.</item>
/// <item>200, 201, 202: <c>Int64.Parse(Data)</c>, the club id.</item>
/// <item>6, 7: a JSON object, <c>{inviteId, name}</c>.</item>
/// <item>everything else: plain text.</item>
/// </list>
/// Players choose the type and the data of the messages they send, so this runs
/// where a message leaves the server, not where one is written.
/// </summary>
public static class MessageWire
{
    public static string Data(int type, string? body)
    {
        body ??= string.Empty;
        return type switch
        {
            2 or 50 or 51 or 130 =>
                int.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                    ? n.ToString(CultureInfo.InvariantCulture) : "0",
            200 or 201 or 202 =>
                long.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                    ? id.ToString(CultureInfo.InvariantCulture) : "0",
            6 or 7 => IsInvite(body) ? body : """{"inviteId":0,"name":""}""",
            _ => body,
        };
    }

    private static bool IsInvite(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("inviteId", out var id)
                && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out _)
                && doc.RootElement.TryGetProperty("name", out var name)
                && name.ValueKind == JsonValueKind.String;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

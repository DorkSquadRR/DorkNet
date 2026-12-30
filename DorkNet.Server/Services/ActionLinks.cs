using System.Text.Json;
using System.Text.Json.Serialization;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>A share code (friend, referral, meetup, club, event, room, …) as it
/// is stored: one <c>actionlink:{CODE}</c> row in <c>PlayerSettings</c>, on the
/// player who made it.</summary>
public sealed class ActionLink(PlayerSettingEntity row, ActionLinkPayload payload)
{
    public const string KeyPrefix = "actionlink:";

    /// <summary><c>PlayerSettingEntity.Value</c> is <c>[MaxLength(1024)]</c>.</summary>
    public const int ValueLimit = 1024;

    /// <summary><c>RecRoom.Sharing.CBKKGBIJHAL</c> (2023.06.21 dump.cs:1248232):
    /// Unknown=-1, Friend=0, Referral=1, Meetup=2, Club=3, PlayerEvent=4,
    /// Room=5, Influencer=6, Photo=7.</summary>
    public const int Friend = 0, Referral = 1;

    public string Code => row.Key[KeyPrefix.Length..];
    public long CreatorId => row.PlayerId;
    public ActionLinkPayload Payload => payload;

    public bool IsUsable =>
        !(payload.ExpiresAt is { } expiry && expiry <= DateTime.UtcNow)
        && !(payload.MaxCount is { } max && payload.Uses >= max);

    internal PlayerSettingEntity Row => row;

    /// <summary>Codes are stored uppercase so a player who types a share code in
    /// lowercase still redeems it.</summary>
    public static string Normalize(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();
}

/// <summary>Everything the client told us at create time, packed into the single
/// <c>PlayerSettings.Value</c> string. Keys are one character each to leave as
/// much of the 1024-character budget as possible for <see cref="Data"/>.</summary>
public sealed class ActionLinkPayload
{
    [JsonPropertyName("d")] public string Data { get; set; } = string.Empty;
    [JsonPropertyName("e")] public DateTime? ExpiresAt { get; set; }
    [JsonPropertyName("m")] public int? MaxCount { get; set; }
    [JsonPropertyName("u")] public int Uses { get; set; }
    [JsonPropertyName("t")] public int CodeType { get; set; }
    [JsonPropertyName("x")] public long? ExtraDataId { get; set; }

    /// <summary>Whether it still fits its row when the uses and the end have
    /// grown as long as they can get.</summary>
    public bool FitsForGood() => JsonSerializer.Serialize(new ActionLinkPayload
    {
        Data = Data, MaxCount = MaxCount, CodeType = CodeType, ExtraDataId = ExtraDataId,
        Uses = int.MaxValue, ExpiresAt = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
    }).Length <= ActionLink.ValueLimit;
}

public static class ActionLinkQueries
{
    /// <summary>The code, used up or not; null when there is none like it.</summary>
    public static async Task<ActionLink?> FindActionLinkAsync(this DorkNetDbContext db, string? code)
    {
        var wanted = ActionLink.Normalize(code);
        if (wanted.Length == 0) return null;
        var key = ActionLink.KeyPrefix + wanted;
        if (await db.PlayerSettings.FirstOrDefaultAsync(s => s.Key == key) is not { } row) return null;
        try
        {
            return JsonSerializer.Deserialize<ActionLinkPayload>(row.Value) is { } payload ? new ActionLink(row, payload) : null;
        }
        catch (JsonException)
        {
            return null; // not one of ours
        }
    }

    /// <summary>Counts one use, right away and in one step, so that two players
    /// can't share the last one. False when the code can't be used (any more).
    /// Call it in a transaction with whatever the use is for, or a failure in
    /// between uses the code up for nothing.</summary>
    /// <param name="renewHours">Lasts this long again from now on, when given.</param>
    public static async Task<bool> TryUseAsync(this DorkNetDbContext db, ActionLink link, int? renewHours = null)
    {
        while (link.IsUsable)
        {
            var before = link.Row.Value;
            link.Payload.Uses++;
            // One that never ends stays that way. Whole seconds: never longer in
            // the row than the time it replaces.
            var renew = renewHours is > 0 && link.Payload.ExpiresAt is not null;
            if (renew) link.Payload.ExpiresAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(renewHours!.Value).ToUnixTimeSeconds()).UtcDateTime;
            var after = JsonSerializer.Serialize(link.Payload);
            if (after.Length > ActionLink.ValueLimit)
            {
                // A code from before FitsForGood was asked: only a limited one needs its count.
                if (link.Payload.MaxCount is not null) return false;
                link.Payload.Uses--;
                if (!renew) return true;
                after = JsonSerializer.Serialize(link.Payload);
                if (after.Length > ActionLink.ValueLimit) return false;
            }
            var saved = await db.PlayerSettings.Where(s => s.Id == link.Row.Id && s.Value == before)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, after));
            await db.Entry(link.Row).ReloadAsync();
            if (saved == 1) return true;
            // Somebody else used it in between: look again.
            if (db.Entry(link.Row).State == EntityState.Detached
                || JsonSerializer.Deserialize<ActionLinkPayload>(link.Row.Value) is not { } now) return false;
            link = new ActionLink(link.Row, now);
        }
        return false;
    }

    /// <summary>Notes that a player used a friend or referral code of
    /// <paramref name="creator"/>. The caller saves.</summary>
    public static async Task RememberCodeOfAsync(this DorkNetDbContext db, long player, long creator)
    {
        var key = $"usedcode:{creator}";
        var row = await db.ObjectiveProgress.FirstOrDefaultAsync(o => o.PlayerId == player && o.Key == key);
        if (row is null) db.ObjectiveProgress.Add(row = new() { PlayerId = player, Key = key });
        row.ClearedAt = DateTime.UtcNow;
    }

    /// <summary>Whether they did so within the last hour, which is the
    /// creator's word that the two may be friends.</summary>
    public static Task<bool> HasUsedCodeOfAsync(this DorkNetDbContext db, long player, long creator)
    {
        var (key, since) = ($"usedcode:{creator}", DateTime.UtcNow.AddHours(-1));
        return db.ObjectiveProgress.AnyAsync(o => o.PlayerId == player && o.Key == key && o.ClearedAt > since);
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using DorkNet.Models.Notification;
using DorkNet.Server.Controllers.API.Avatar.V2;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>How far each player is with this week's challenges, and the gift
/// box for finishing enough of them.</summary>
public sealed class WeeklyChallengeService(
    DorkNetDbContext db,
    ServerSettingsService settings,
    StoreService store,
    NotificationService notifications)
{
    /// <summary>The game says "Complete any 3 to earn this week's reward!"
    /// (<c>WeeklyChallengeManager.MIN_REQUIRED</c>).</summary>
    private const int Needed = 3;
    private const int RecCenterTokens = 2;

    public sealed record Challenge(int Id, WeeklyChallengeTemplate Template, string Config, bool Complete);

    /// <summary><paramref name="EnoughDone"/>: the player finished as many as
    /// the reward asks for. The client then shows "Challenges complete!"
    /// instead of the list.</summary>
    public sealed record Week(
        int Id, bool EnoughDone, IReadOnlyList<Challenge> Challenges,
        WeeklyChallengeReward Reward, StoreItemEntity? Item);

    public async Task<Week> GetAsync(long? playerId, int week)
    {
        var weekly = await settings.GetWeeklyChallengesAsync(week);
        var prefix = KeyPrefix(week);
        var rows = playerId is long me
            ? await db.ObjectiveProgress.AsNoTracking()
                .Where(o => o.PlayerId == me && o.Key.StartsWith(prefix))
                .ToDictionaryAsync(o => o.Key)
            : [];
        var challenges = weekly.Challenges.Select(c =>
        {
            var row = rows.GetValueOrDefault(prefix + c.Index);
            return new Challenge(ChallengeId(week, c.Index), c, WithCount(c.Config, row), row?.IsCompleted ?? false);
        }).ToList();
        return new Week(week, IsEnough(challenges.Count(c => c.Complete), challenges.Count),
            challenges, weekly.Reward, await ItemAsync(weekly.Reward, week));
    }

    /// <summary>Keeps what the game counted. Null when there is no such
    /// challenge in this week or the last one, which a game that was going on
    /// at midnight may still report.</summary>
    public async Task<Week?> UpdateAsync(long playerId, int week, int challengeId, string? config, bool complete)
    {
        var now = WeeklyChallengeCatalog.WeekOf(DateTime.UtcNow);
        if (week != now && week != now - 1) return null;
        var weekly = await settings.GetWeeklyChallengesAsync(week);
        var challenge = weekly.Challenges.FirstOrDefault(c => ChallengeId(week, c.Index) == challengeId);
        if (challenge is null) return null;

        await using (var tx = await db.BeginForPlayerAsync(playerId))
        {
            var row = await db.ObjectiveRowAsync(playerId, KeyPrefix(week) + challenge.Index);
            if (!row.IsCompleted)
            {
                // Counts only go up, whatever order two reports arrive in.
                row.Progress = Math.Max(row.Progress, CountIn(config));
                if (complete) (row.IsCompleted, row.ClearedAt) = (true, DateTime.UtcNow);
                await db.SaveChangesAsync();
            }
            await tx.CommitAsync();
        }

        var state = await GetAsync(playerId, week);
        if (state.EnoughDone) await RewardAsync(playerId, state);
        return state;
    }

    /// <summary>The box is in the player's gift list until they open it, like
    /// every other one.</summary>
    private async Task RewardAsync(long playerId, Week week)
    {
        var key = $"reward:weekly-challenge:{week.Id}";
        if (await db.ObjectiveProgress.AnyAsync(o => o.PlayerId == playerId && o.Key == key)) return;

        var box = BoxWith(week.Reward, playerId);
        if (week.Item is { } item && !await store.HasOrAwaitsAsync(playerId, item))
        {
            box = StoreService.BoxWith(item, playerId);
            box.Xp = week.Reward.Xp;
        }
        box.Message = "You finished this week's challenges!";
        db.GiftPackages.Add(box);
        var paid = new ObjectiveProgressEntity { PlayerId = playerId, Key = key, IsCompleted = true, ClearedAt = DateTime.UtcNow };
        db.ObjectiveProgress.Add(paid);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Two reports at once: the unique key lets one of them pay.
            db.Entry(box).State = EntityState.Detached;
            db.Entry(paid).State = EntityState.Detached;
            if (await db.ObjectiveProgress.AnyAsync(o => o.PlayerId == playerId && o.Key == key)) return;
            throw;
        }
        await notifications.GiftArrivedAsync(box);
    }

    /// <summary>An unsaved gift box with what the admin panel set.</summary>
    public static GiftPackageEntity BoxWith(WeeklyChallengeReward reward, long recipientId) => new()
    {
        RecipientPlayerId = recipientId,
        // The type stays null when there is no avatar item, so the client
        // doesn't render an empty outfit tile.
        AvatarItemType = string.IsNullOrWhiteSpace(reward.AvatarItemDesc) ? null
            : StoreService.IsHairDyeColor(reward.AvatarItemDesc) ? 1 : 0,
        AvatarItemDescOrHairDyeDesc = reward.AvatarItemDesc,
        ConsumableItemDesc = reward.ConsumableItemDesc,
        EquipmentPrefabName = reward.EquipmentPrefabName,
        EquipmentModificationGuid = reward.EquipmentModificationGuid,
        CurrencyType = reward.Tokens > 0 ? RecCenterTokens : 0,
        Currency = reward.Tokens,
        Xp = reward.Xp,
        Level = reward.Level,
        GiftContext = reward.GiftContext,
        GiftRarity = reward.GiftRarity,
        Platform = -1,
        PackageVariant = "Standard",
    };

    /// <summary>The store item a week gives, the same one for everybody.</summary>
    private async Task<StoreItemEntity?> ItemAsync(WeeklyChallengeReward reward, int week)
    {
        if (!reward.ItemOfTheWeek) return null;
        var clothes = db.StoreItems.AsNoTracking().Where(i => i.IsActive && i.CurrencyType == RecCenterTokens
            && i.Slug.StartsWith("wardrobe-") && i.Price >= 500 && i.Price <= 2000);
        var count = await clothes.CountAsync();
        // A prime step, so neighbouring weeks don't give neighbouring items.
        return count == 0 ? null : await clothes.OrderBy(i => i.Id).Skip((int)(week * 7919L % count)).FirstAsync();
    }

    private static bool IsEnough(int done, int all) => all > 0 && done >= Math.Min(Needed, all);

    private static string KeyPrefix(int week) => $"challenge:{week}:";

    // Up to ten challenges a week (ServerSettingsService).
    private static int ChallengeId(int week, int index) => week * 10 + index;

    /// <summary>The client carries on from the count in the config it gets.</summary>
    private static string WithCount(string config, ObjectiveProgressEntity? row)
    {
        if (row is null || row.Progress <= 0 && !row.IsCompleted || Counter(config) is not { } counter) return config;
        var target = Number(counter["t"]);
        // Without its "c" (finished) the client counts it as finished once more.
        if (row.IsCompleted) counter["c"] = true;
        counter["cc"] = row.IsCompleted ? target : Math.Clamp((int)row.Progress, 0, Math.Max(target - 1, 0));
        return counter.ToJsonString();
    }

    private static int CountIn(string? config) => Counter(config) is { } counter ? Math.Clamp(Number(counter["cc"]), 0, 100_000) : 0;

    private static JsonObject? Counter(string? config)
    {
        if (string.IsNullOrWhiteSpace(config)) return null;
        try
        {
            return JsonNode.Parse(config) is JsonObject root && Number(root["ct"]) == 1 ? root : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : 0;
}

public static class ObjectiveRows
{
    /// <summary>The player's row with this key, made and saved when it isn't
    /// there. Two requests at once end up with the same one.</summary>
    public static async Task<ObjectiveProgressEntity> ObjectiveRowAsync(this DorkNetDbContext db, long playerId, string key)
    {
        Task<ObjectiveProgressEntity?> Find() => db.ObjectiveProgress.FirstOrDefaultAsync(o => o.PlayerId == playerId && o.Key == key);
        if (await Find() is { } known) return known;
        var made = new ObjectiveProgressEntity { PlayerId = playerId, Key = key };
        db.ObjectiveProgress.Add(made);
        try
        {
            await db.SaveChangesAsync();
            return made;
        }
        catch (DbUpdateException)
        {
            db.Entry(made).State = EntityState.Detached;
            if (await Find() is { } theirs) return theirs;
            throw;
        }
    }
}

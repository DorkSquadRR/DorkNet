using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.ProgressionApi;

/// <summary>
/// api.rec.net/api/{challenge,checklist,objectives}/* — daily
/// challenges, onboarding checklist, and the full objectives surface
/// (myprogress, cleargroup, updateobjective, completegroup). All
/// concepts share the same persistence model:
/// <see cref="ObjectiveProgressEntity"/> rows keyed by a prefix:
/// <c>challenge:{id}</c>, <c>checklist:{id}</c>, <c>group:{id}</c>,
/// <c>obj:{group}:{index}</c>.
/// </summary>
[ApiController]
public class ProgressionController(
    DorkNetDbContext db,
    LevelService level,
    WeeklyChallengeService weeklyChallenges,
    StoreService store) : ControllerBase
{
    private long Me => this.RequireCurrentPlayerId();
    private long? MeOrNull => this.CurrentPlayerId();
    private const int RecCenterTokens = 2;
    private const string ChecklistKeyPrefix = "checklist:";

    /// <summary>The objective group the client files the new-player
    /// challenges under.</summary>
    private const int ChecklistObjectiveGroup = 3;

    /// <summary>The objective group of the daily challenges.</summary>
    private const int DailyObjectiveGroup = 0;

    // ── Challenges ───────────────────────────────────────────────────────

    /// <summary>GET <c>api/challenge/v{1,2}/getCurrent</c> — returns
    /// this week's challenges (NOT a flat challenge object).
    /// Verified against
    /// <c>Cpp2IL_ISIL/.../RecNet/Challenges.txt:105-184</c>
    /// (<c>GetCurrentChallenges</c> hits this URL and parses as
    /// <c>ChallengeMap</c>). Wire shape per
    /// <c>RecNet/ChallengeMap.txt:540-616</c>:
    ///
    ///   <c>ChallengeMapId</c> (int, required), <c>CompletedRequired</c>
    ///   (bool, required; whether THIS player finished as many as the reward
    ///   asks for, the page then says "Challenges complete!"), <c>StartAt</c>/<c>EndAt</c>/<c>ServerTime</c>
    ///   (DateTime, required), <c>Challenges</c> (List&lt;RecNetChallenge&gt;,
    ///   required), <c>Gift</c> (ChallengeGift, required),
    ///   <c>ChallengeThemeString</c> (string, optional).
    ///
    /// Each <c>RecNetChallenge</c> requires only <c>ChallengeId</c>;
    /// <c>Name</c>/<c>Config</c>/<c>Description</c>/<c>Tooltip</c>/<c>Complete</c>
    /// are optional. Each <c>ChallengeGift</c> requires <c>GiftDropId</c>,
    /// <c>Xp</c>, <c>Level</c>, <c>GiftContext</c>, <c>GiftRarity</c>.
    ///
    /// Previous flat-challenge response crashed
    /// <c>ChallengeMap.Deserialize</c> at <c>Util.GetKey("ChallengeMapId")</c>.</summary>
    [HttpGet("api/challenge/v1/getCurrent")]
    [HttpGet("api/challenge/v2/getCurrent")]
    public async Task<IActionResult> CurrentChallenge()
    {
        var now = DateTime.UtcNow;
        var week = await weeklyChallenges.GetAsync(MeOrNull, WeeklyChallengeCatalog.WeekOf(now));
        var start = WeeklyChallengeCatalog.StartOf(week.Id);
        var reward = week.Reward;
        var item = week.Item is null ? null : StoreService.BoxWith(week.Item, 0);

        return Ok(new
        {
            ChallengeMapId = week.Id,
            CompletedRequired = week.EnoughDone,
            StartAt = start,
            EndAt = start.AddDays(7),
            ServerTime = now,
            // Required, also when empty. The page shows it as "If you own the
            // reward, you'll get a {0} instead."
            FallbackGiftName = week.Item is not null && reward.Tokens > 0 ? $"gift of {reward.Tokens} tokens" : string.Empty,
            ChallengeThemeString = "Weekly",
            Challenges = week.Challenges.Select(c => new
            {
                ChallengeId = c.Id,
                c.Template.Name,
                c.Config,
                // This is the text on the page; the name isn't shown.
                Description = c.Template.Description.Length > 0 ? c.Template.Description : c.Template.Name,
                c.Template.Tooltip,
                c.Complete,
            }),
            Gift = new
            {
                GiftDropId = week.Item is { } drop ? (int)(drop.Id & 0x7fffffff)
                    : reward.GiftDropId != 0 ? reward.GiftDropId : week.Id,
                AvatarItemDesc = item?.AvatarItemDescOrHairDyeDesc ?? reward.AvatarItemDesc,
                reward.ConsumableItemDesc,
                reward.EquipmentPrefabName,
                reward.EquipmentModificationGuid,
                reward.Xp,
                reward.Level,
                reward.GiftContext,
                reward.GiftRarity,
            },
        });
    }

    public sealed class UpdateChallengeRequest
    {
        public int ChallengeMapId { get; set; }
        public int ChallengeId { get; set; }

        /// <summary>The challenge as the client got it, with what it has
        /// counted since.</summary>
        public string? Config { get; set; }
        public bool Complete { get; set; }
    }

    /// <summary>POST <c>api/challenge/v2/updateProgress</c> — sent each time a
    /// weekly challenge counted something. The client ignores the answer.</summary>
    [HttpPost("api/challenge/v1/updateProgress")]
    [HttpPost("api/challenge/v2/updateProgress")]
    [Authorize]
    public async Task<IActionResult> UpdateChallengeProgress(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))] UpdateChallengeRequest? req)
    {
        if (req is null) return BadRequest();
        var week = await weeklyChallenges.UpdateAsync(Me, req.ChallengeMapId, req.ChallengeId, req.Config, req.Complete);
        if (week is null) return NotFound();
        var challenge = week.Challenges.First(c => c.Id == req.ChallengeId);
        return Ok(new
        {
            ChallengeMapId = week.Id,
            ChallengeId = challenge.Id,
            challenge.Config,
            challenge.Complete,
        });
    }

    // ── Checklist ────────────────────────────────────────────────────────

    /// <summary>GET <c>api/checklist/v{1,2}/current</c> — returns
    /// a flat <c>List&lt;ChecklistObjective&gt;</c>, NOT a wrapper
    /// object. Wire shape per
    /// <c>Cpp2IL_CS/.../RecNet/Checklist.cs</c>:
    /// <c>Order(int), Objective(ObjectiveType int), Count(int),
    /// CreditAmount(int)</c>. All four keys are required
    /// (<c>Util.GetKey</c>, not <c>OrDefault</c>).
    ///
    /// There is no per-item "done" flag here: the client looks each item up
    /// by Order in <see cref="MyObjectiveProgress"/>. Returning an empty list ([]) is also valid
    /// per the deserialiser (List wrapper accepts empty).</summary>
    [HttpGet("api/checklist/v1/current")]
    [HttpGet("api/checklist/v2/current")]
    public IActionResult CurrentChecklist() =>
        Ok(NewPlayerChallengeCatalog.All.Select(c => new
        {
            c.Order,
            c.Objective,
            Count = 1,
            CreditAmount = NewPlayerChallengeCatalog.Tokens,
        }));

    public sealed class CompleteChecklistRequest
    {
        public int Id { get; set; }
        public int ItemIndex { get; set; }
    }

    [HttpPost("api/checklist/v1/complete")]
    [HttpPost("api/checklist/v2/complete")]
    [Authorize]
    public async Task<IActionResult> CompleteChecklist([FromBody] CompleteChecklistRequest req)
    {
        var pid = Me;
        if (NewPlayerChallengeCatalog.Find(req.ItemIndex != 0 ? req.ItemIndex : req.Id) is not { } challenge)
            return NotFound();
        if ((await DoneChallengesAsync(pid)).Contains(challenge.Order))
            return NoContent();
        var row = await db.ObjectiveRowAsync(pid, $"{ChecklistKeyPrefix}{challenge.Order}");
        // Done and its box together: without the box it could never be asked for again.
        await using var tx = await db.Database.BeginTransactionAsync();
        // Of two reports at once only one finds it unfinished, and pays.
        if (await db.ObjectiveProgress.Where(o => o.Id == row.Id && !o.IsCompleted)
                .ExecuteUpdateAsync(o => o.SetProperty(r => r.IsCompleted, true).SetProperty(r => r.ClearedAt, DateTime.UtcNow)) == 0)
            return NoContent();

        // The client opens what comes back as a gift box (reader FKANCKLCCDI)
        // and api/avatar/v2/gifts/consume pays out what is in it.
        var item = challenge.Reward is { } reward
            ? (await store.PickRewardItemsAsync(1, Random.Shared.Next(), pid, reward)).FirstOrDefault()
            : null;
        var gift = item is null
            ? new GiftPackageEntity
            {
                RecipientPlayerId = pid,
                CurrencyType = RecCenterTokens,
                Currency = NewPlayerChallengeCatalog.Tokens,
                Platform = -1,
                PackageVariant = "Standard",
            }
            : StoreService.BoxWith(item, pid);
        gift.Xp = NewPlayerChallengeCatalog.Xp;
        gift.Message = "Challenge complete!";
        db.GiftPackages.Add(gift);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(global::DorkNet.Server.Controllers.API.Avatar.V2.AvatarGiftsController.ToWire(gift));
    }

    /// <summary>The Order of every new-player challenge this player finished.</summary>
    private async Task<HashSet<int>> DoneChallengesAsync(long playerId) =>
        (await db.ObjectiveProgress
            .Where(o => o.PlayerId == playerId && o.IsCompleted && o.Key.StartsWith(ChecklistKeyPrefix))
            .Select(o => o.Key).ToListAsync())
        .Select(key => int.TryParse(key[ChecklistKeyPrefix.Length..], out var order) ? NewPlayerChallengeCatalog.Find(order)?.Order : null)
        .OfType<int>().ToHashSet();

    // ── Objectives bulk-complete (real persistence) ──────────────────────

    /// <summary>POST <c>api/objectives/v1/completegroup</c> — replaces
    /// the previous shape-stub in MissingEndpointsController. Now
    /// upserts a real <see cref="ObjectiveProgressEntity"/> row keyed
    /// by <c>group:{id}</c>.</summary>
    public sealed class UpdateObjectiveRequest
    {
        public int Group { get; set; }
        public int Index { get; set; }

        /// <summary>How many so far, not a fraction: 2 for two goals out of
        /// three (<c>PlayerObjectiveTracker.GetObjectiveProgress</c>).</summary>
        public float Progress { get; set; }
        public bool IsCompleted { get; set; }
    }

    /// <summary>POST <c>api/objectives/v1/updateobjective</c> — per-
    /// objective progress update. Was previously caught by the
    /// namespace wildcard returning <c>[]</c>; now persists to
    /// <see cref="ObjectiveProgressEntity"/> keyed
    /// <c>obj:{group}:{index}</c> so progress survives sessions.
    /// Wire shape from <c>RecNet.Objectives.UpdateObjectiveProgress</c>.</summary>
    [HttpPost("api/objectives/v1/updateobjective")]
    [Authorize]
    public async Task<IActionResult> UpdateObjective([FromBody] UpdateObjectiveRequest req)
    {
        var pid = Me;
        var key = $"obj:{req.Group}:{req.Index}";
        // Of two reports at once the later one sees what the first one saved.
        await using var tx = await db.BeginForPlayerAsync(pid);
        var row = await db.ObjectiveRowAsync(pid, key);
        row.Progress = Math.Max(row.Progress, float.IsFinite(req.Progress) ? Math.Clamp(req.Progress, 0f, 100_000f) : 0f);
        if (req.IsCompleted && !row.IsCompleted)
            (row.IsCompleted, row.ClearedAt) = (true, DateTime.UtcNow);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new
        {
            // 2020.12 NMEKJOABIFC.PPGFHEDFBEA: HasClaimedReward (not IsRewarded).
            req.Index,
            req.Group,
            row.Progress,
            VisualProgress = row.Progress,
            row.IsCompleted,
            HasClaimedReward = await IsRewardedAsync(pid, key),
        });
    }

    [HttpPost("api/objectives/v1/completegroup")]
    [Authorize]
    public async Task<IActionResult> CompleteGroup([FromBody] CompleteGroupBody body)
    {
        var pid = Me;
        var key = $"group:{body.Group}";
        var row = await db.ObjectiveProgress.FirstOrDefaultAsync(o => o.PlayerId == pid && o.Key == key);
        if (row is null)
        {
            row = new ObjectiveProgressEntity { PlayerId = pid, Key = key };
            db.ObjectiveProgress.Add(row);
        }
        row.IsCompleted = true;
        row.ClearedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        var rewarded = await GrantObjectiveGroupRewardAsync(pid, body.Group);
        return Ok(new
        {
            Group = body.Group,
            IsCompleted = true,
            ClearedAt = row.ClearedAt!.Value.ToString("o"),
            RequiresCompleteOnServer = false,
            IsRewarded = true,
            Rewarded = rewarded,
        });
    }

    public sealed class CompleteGroupBody { public int Group { get; set; } }

    /// <summary>GET <c>api/objectives/v1/myprogress</c> +
    /// <c>api/players/v2/objectives</c> — the watch's daily/weekly
    /// objectives checklist. Returns
    /// <c>{Objectives: [...], ObjectiveGroups: [...]}</c> per
    /// <c>Objectives.MyProgress.Deserialize</c> (RVA 0x14510A0).
    /// Empty lists are acceptable; both keys must be present.
    ///
    /// A finished new-player challenge is listed here too, as group
    /// <see cref="ChecklistObjectiveGroup"/> with the challenge's Order as
    /// its Index: <c>checklist/current</c> has no done flag, and the client
    /// ticks a challenge only from this list
    /// (<c>BABPDANKFPO..ctor</c> → <c>MPFKMJBHKIM.GHNHFNJJJPD(3, Order)</c>).</summary>
    [HttpGet("api/objectives/v1/myprogress")]
    [HttpGet("api/players/v2/objectives")]
    public async Task<IActionResult> MyObjectiveProgress()
    {
        var pid = this.CurrentPlayerId();
        if (pid is not long me)
            return Ok(new { Objectives = Array.Empty<object>(), ObjectiveGroups = Array.Empty<object>() });

        var rows = await db.ObjectiveProgress
            .Where(o => o.PlayerId == me)
            .ToListAsync();

        var rewardKeys = rows
            .Where(o => o.Key.StartsWith("reward:"))
            .Select(o => o.Key["reward:".Length..])
            .ToHashSet(StringComparer.Ordinal);

        var challenges = await DoneChallengesAsync(me);

        var objectives = rows
            .Where(o => o.Key.StartsWith("obj:"))
            .Select(o => (Row: o, At: ParseObjectiveKey(o.Key)))
            // The client keeps the first row it reads for an objective.
            .Where(o => o.At.Group != ChecklistObjectiveGroup || !challenges.Contains(o.At.Index))
            .Select(x =>
            {
                var (o, (grp, idx)) = x;
                // 2020.12 NMEKJOABIFC.PPGFHEDFBEA reads Index, Group, Progress,
                // VisualProgress, IsCompleted, HasClaimedReward (NOT IsRewarded).
                // Missing HasClaimedReward → KeyNotFoundException → "Couldn't
                // download progress data" → BootSequence kick to LogoutScene.
                return new
                {
                    Index = idx,
                    Group = grp,
                    Progress = CountOf(o),
                    VisualProgress = CountOf(o),
                    IsCompleted = o.IsCompleted,
                    HasClaimedReward = rewardKeys.Contains(o.Key),
                };
            })
            .Concat(challenges.Order().Select(order => new
            {
                Index = order,
                Group = ChecklistObjectiveGroup,
                Progress = 1f,
                VisualProgress = 1f,
                IsCompleted = true,
                HasClaimedReward = true, // checklist/complete pays right away
            }));

        var groups = rows
            .Where(o => o.Key.StartsWith("group:"))
            .Select(o => new
            {
                Group = int.TryParse(o.Key["group:".Length..], out var g) ? g : 0,
                IsCompleted = o.IsCompleted,
                ClearedAt = o.ClearedAt ?? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                RequiresCompleteOnServer = false,
                IsRewarded = rewardKeys.Contains(o.Key),
            });

        return Ok(new { Objectives = objectives, ObjectiveGroups = groups });

        // Rows from before the count was kept only say that it was finished.
        static float CountOf(ObjectiveProgressEntity o) => o.IsCompleted ? Math.Max(o.Progress, 1f) : o.Progress;
    }

    /// <summary>POST <c>api/objectives/v1/cleargroup</c> — a new day: the
    /// client starts a group over when its <c>ClearedAt</c> is on another day
    /// of the player's own calendar than today
    /// (<c>PlayerObjectiveTracker.ClearStaleProgress</c>). Nothing was earned
    /// by that. Response is a single <c>ObjectiveGroupProgress</c> with
    /// Group/IsCompleted/ClearedAt required keys;
    /// <c>RequiresCompleteOnServer</c> is optional.</summary>
    [HttpPost("api/objectives/v1/cleargroup")]
    [Authorize]
    public async Task<IActionResult> ClearGroup(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))] CompleteGroupBody? body)
    {
        var pid = Me;
        var group = body?.Group ?? DailyObjectiveGroup;
        var row = await db.ObjectiveRowAsync(pid, $"group:{group}");
        (row.IsCompleted, row.ClearedAt) = (false, DateTime.UtcNow);
        await db.SaveChangesAsync();
        var prefix = $"obj:{group}:";
        await db.ObjectiveProgress.Where(o => o.PlayerId == pid && o.Key.StartsWith(prefix)).ExecuteDeleteAsync();

        return Ok(new
        {
            Group = group,
            IsCompleted = false,
            ClearedAt = row.ClearedAt!.Value.ToString("o"),
            RequiresCompleteOnServer = false,
            IsRewarded = false,
        });
    }

    /// <summary>POST <c>api/players/v1/objectives</c> +
    /// <c>api/players/v2/objectives</c> — batched ProgressionManager
    /// completion records (the watch's
    /// <c>ACJLCBNBJDK.EIFPPIPOIHB(List&lt;PIHHFPDKFAG&gt;)</c>; body is a
    /// JSON array of <c>{objectiveType: int, additionalXp: int,
    /// inParty: bool}</c>). Grants XP + RecCenter tokens via
    /// <see cref="RewardForObjectiveType"/>, each once a day
    /// (<see cref="DailyPayouts"/>), so a re-submission is a no-op. Returns the
    /// granted XP / currency + post-grant balance so the watch UI can
    /// refresh without a follow-up GET.</summary>
    [HttpPost("api/players/v1/objectives")]
    [HttpPost("api/players/v2/objectives")]
    [Authorize]
    public async Task<IActionResult> CompletePlayerObjectives([FromBody] List<PlayerObjectiveCompletionRecord>? records)
    {
        var pid = Me;
        var grantedXp = 0;
        var grantedTokens = 0;
        await using var tx = await db.BeginForPlayerAsync(pid);
        var day = await db.DayKeyAsync(pid);
        foreach (var record in records ?? new())
        {
            var (xp, tokens, reason) = RewardForObjectiveType(record.ObjectiveType, record.AdditionalXp);
            if (xp <= 0 && tokens <= 0) continue;
            if (await db.PaidTwiceTodayAsync(pid, reason)) continue;
            if (await GrantRewardOnceAsync(pid, $"{reason}:{day}", xp, tokens, reason))
            {
                grantedXp += xp;
                grantedTokens += tokens;
            }
        }
        await tx.CommitAsync();

        var balance = await level.GetBalanceAsync(pid, RecCenterTokens);
        return Ok(new
        {
            GrantedXp = grantedXp,
            GrantedCurrency = grantedTokens,
            CurrencyType = RecCenterTokens,
            Balance = balance,
            BalanceType = 0,
        });
    }

    public sealed class PlayerObjectiveCompletionRecord
    {
        public int ObjectiveType { get; set; }
        public bool InParty { get; set; }
        public int AdditionalXp { get; set; }
    }

    private static (int Group, int Index) ParseObjectiveKey(string key)
    {
        const string prefix = "obj:";
        if (!key.StartsWith(prefix)) return (-1, -1);
        var rest = key[prefix.Length..];
        var colon = rest.IndexOf(':');
        if (colon <= 0) return (-1, -1);
        var grp = int.TryParse(rest[..colon], out var g) ? g : -1;
        var idx = int.TryParse(rest[(colon + 1)..], out var i) ? i : -1;
        return (grp, idx);
    }

    private async Task<bool> GrantObjectiveGroupRewardAsync(long playerId, int group)
    {
        var (xp, tokens, name) = group switch
        {
            0 => (150, 150, "daily-objectives"),
            1 => (100, 100, "new-player-punch-card"),
            2 => (75, 75, "orientation-checklist"),
            _ => (50, 50, $"objective-group-{group}"),
        };
        return await GrantRewardOnceAsync(playerId, $"group:{group}", xp, tokens, name);
    }

    private static (int Xp, int Tokens, string Reason) RewardForObjectiveType(int objectiveType, int additionalXp)
    {
        var xp = Math.Max(additionalXp, 0);
        return objectiveType switch
        {
            10 or 11 or 12 => (Math.Max(xp, 25), 25, $"daily-objective:{objectiveType}"),
            13 => (Math.Max(xp, 150), 150, "all-daily-objectives"),
            14 => (Math.Max(xp, 50), 0, "complete-any-daily"),
            15 => (Math.Max(xp, 75), 0, "complete-any-weekly"),
            25 => (Math.Max(xp, 25), 25, "nux-punchcard-objective"),
            26 => (Math.Max(xp, 100), 100, "nux-all-punchcard-objectives"),
            _ => (xp, 0, $"objective:{objectiveType}"),
        };
    }

    private async Task<bool> IsRewardedAsync(long playerId, string rewardKey) =>
        await db.ObjectiveProgress.AnyAsync(o =>
            o.PlayerId == playerId && o.Key == $"reward:{rewardKey}" && o.IsCompleted);

    private async Task<bool> GrantRewardOnceAsync(long playerId, string rewardKey, int xp, int tokens, string reason)
    {
        var sentinelKey = $"reward:{rewardKey}";
        var exists = await db.ObjectiveProgress.AnyAsync(o =>
            o.PlayerId == playerId && o.Key == sentinelKey && o.IsCompleted);
        if (exists) return false;

        db.ObjectiveProgress.Add(new ObjectiveProgressEntity
        {
            PlayerId = playerId,
            Key = sentinelKey,
            IsCompleted = true,
            ClearedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        if (xp > 0) await level.AwardXpAsync(playerId, xp, reason);
        if (tokens > 0) await level.GrantCurrencyAsync(playerId, RecCenterTokens, tokens, reason);
        return true;
    }

    private static object BalanceUpdateResponse(long balance, int currencyType, int delta, int balanceAddType) => new
    {
        Balance = balance,
        CurrencyType = currencyType,
        BalanceType = 0,
        Platform = 0,
        BalanceUpdates = new[]
        {
            new
            {
                UpdateResponse = 0,
                Data = delta <= 0
                    ? Array.Empty<object>()
                    : new object[]
                    {
                        new
                        {
                            BalanceAddType = balanceAddType,
                            BaseAward = delta,
                            BonusAward = 0,
                            RateLimit = 0,
                            CurrentCount = 1,
                            Total = delta,
                            BalanceType = 0,
                            BalanceInGiftBox = false,
                        },
                    },
            },
        },
    };
}

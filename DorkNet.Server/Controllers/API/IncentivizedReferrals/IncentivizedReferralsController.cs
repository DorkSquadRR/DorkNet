using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.IncentivizedReferrals;

[ApiController]
[Authorize]
[Route("api/incentivizedreferrals")]
public class IncentivizedReferralsController(DorkNetDbContext db, StoreService store) : ControllerBase
{
    private long Me => this.RequireCurrentPlayerId();

    /// <summary><c>ReferralReward</c> in the client's game-reward enum.</summary>
    private const int ReferralRewardType = 6;

    private const int StatusLocked = 0;
    private const int StatusUnlocked = 1;
    private const int StatusClaimed = 2;

    /// <summary>How many friends each reward takes. A reward is one
    /// choose-1-of-3 selection.</summary>
    private static readonly (int Id, int Friends)[] Tiers = [(1, 1), (2, 3), (3, 5), (4, 10)];

    private static string ClaimKey(int tier) => $"referral:claimed:{tier}";

    /// <summary>When the caller's friends joined, oldest first.</summary>
    private async Task<List<DateTime>> ReferralTimesAsync()
    {
        var prefix = $"referral:credited:{Me}:";
        var values = await db.PlayerSettings
            .Where(s => s.Key.StartsWith(prefix))
            .Select(s => s.Value)
            .ToListAsync();
        return values
            .Select(v => DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                ? at : DateTime.UnixEpoch)
            .Order()
            .ToList();
    }

    /// <summary>Claimed tiers and when. The first tier used to pay out under
    /// its own key, and those players keep it.</summary>
    private async Task<Dictionary<int, DateTime?>> ClaimedTiersAsync()
    {
        var me = Me;
        var rows = await db.PlayerSettings
            .Where(s => s.PlayerId == me
                        && (s.Key == "referral:reward_claimed" || s.Key.StartsWith("referral:claimed:")))
            .Select(s => new { s.Key, s.Value })
            .ToListAsync();
        var claimed = new Dictionary<int, DateTime?>();
        foreach (var row in rows)
        {
            var tier = row.Key == "referral:reward_claimed" ? 1
                : int.TryParse(row.Key.AsSpan("referral:claimed:".Length), out var n) ? n : 0;
            claimed[tier] = DateTime.TryParse(row.Value, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null;
        }
        return claimed;
    }

    /// <summary>The referral page: how many friends joined and the reward
    /// track (reader IFFEHJEPKOH: <c>{ReferralsVerifiedCount,
    /// PlayerReferralRewards}</c>).</summary>
    [HttpGet("")]
    [HttpGet("progress")]
    [RecNetEnvelope(Noun = "reward")]
    public async Task<IActionResult> Progress()
    {
        var referred = await ReferralTimesAsync();
        var claimed = await ClaimedTiersAsync();
        // The tier being worked towards: the first one not reached yet.
        var current = Tiers.FirstOrDefault(t => referred.Count < t.Friends).Id;
        return Ok(new
        {
            ReferralsVerifiedCount = referred.Count,
            PlayerReferralRewards = Tiers.Select(t => new
            {
                UnlockedAt = referred.Count >= t.Friends ? referred[t.Friends - 1] : (DateTime?)null,
                ClaimedAt = claimed.GetValueOrDefault(t.Id),
                Status = claimed.ContainsKey(t.Id) ? StatusClaimed
                    : referred.Count >= t.Friends ? StatusUnlocked
                    : StatusLocked,
                ReferralRewardTier = new
                {
                    ReferralRewardTierId = t.Id,
                    RequiredReferralCount = t.Friends,
                    RewardSelectionCount = 1,
                },
                IsCurrentTier = t.Id == current,
            }).ToList(),
        });
    }

    /// <summary>The caller's referred players, paged.
    ///
    /// <c>FGLDKEJLAKB&lt;GPJIMAHMAIO&gt; EGEEFJHAGAM(Int32? take, String continuationToken)</c>
    /// (RecNet.Runtime/LINKIECPDML.txt:337) builds this through the URL builder
    /// LPPEFJMCJFN ("api/incentivizedreferrals/" + "referrals", :677-701, with
    /// <c>take</c> and <c>continuationToken</c> query params at :716/:737) — which
    /// is why the plain route-literal sweep never saw it — and issues a GET
    /// (:164-170). Reply formatter KOEEACLMAFE.txt:203-238:
    /// <c>{Referrals: [...], ContinuationToken: string}</c>; each entry
    /// (ADAFNGNADFH.txt:279-346) is <c>{InviteeAccountId: Int32, CreatedAt:
    /// DateTime, VerifiedAt: DateTime?}</c>.
    ///
    /// A referral is recorded when a brand-new player redeems the caller's
    /// referral code (LinkController.CreditReferralAsync), and that redemption
    /// is what counts it, so it is verified at the moment it is created. The
    /// continuation token is the next offset; null once the list is exhausted.</summary>
    [HttpGet("referrals")]
    public async Task<IActionResult> Referrals([FromQuery] int? take, [FromQuery] string? continuationToken)
    {
        var size = Math.Clamp(take ?? 20, 1, 100);
        var offset = int.TryParse(continuationToken, out var parsed) && parsed > 0 ? parsed : 0;
        var prefix = $"referral:credited:{Me}:";

        var rows = await db.PlayerSettings
            .Where(s => s.Key.StartsWith(prefix))
            .OrderByDescending(s => s.Id)
            .Skip(offset)
            .Take(size + 1)
            .Select(s => new { s.PlayerId, s.Value })
            .ToListAsync();

        var page = rows.Take(size).Select(r =>
        {
            var at = DateTime.TryParse(r.Value, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var credited)
                ? credited
                : DateTime.UnixEpoch;
            return new
            {
                InviteeAccountId = (int)r.PlayerId,
                CreatedAt = at,
                VerifiedAt = (DateTime?)at,
            };
        }).ToList();

        return Ok(new
        {
            Referrals = page,
            ContinuationToken = rows.Count > size ? (offset + size).ToString() : null,
        });
    }

    /// <summary>POST <c>claim</c>, form <c>ReferralRewardId</c>: claim one
    /// tier. The answer is the list of reward selections to choose from, the
    /// same rows <c>api/gamerewards/v1/pending</c> returns, and
    /// <c>api/gamerewards/v1/select</c> grants the pick. A tier that is locked
    /// or already claimed answers an empty list.</summary>
    [HttpPost("claim")]
    [RecNetEnvelope(Noun = "reward")]
    public async Task<IActionResult> Claim(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))] ClaimRequest req)
    {
        var me = Me;
        var tier = Tiers.FirstOrDefault(t => t.Id == req.ReferralRewardId);
        if (tier.Id == 0
            || (await ReferralTimesAsync()).Count < tier.Friends
            || (await ClaimedTiersAsync()).ContainsKey(tier.Id))
            return Ok(Array.Empty<object>());

        var row = new GameRewardSelectionEntity
        {
            PlayerId = me,
            RewardType = ReferralRewardType,
            Message = tier.Friends == 1
                ? "A friend joined! Choose a reward"
                : $"{tier.Friends} friends joined! Choose a reward",
        };
        var offered = await store.PickRewardItemsAsync(3, unchecked((int)(me * 397 + tier.Id)), me);
        if (offered.Count > 0) row.Offer1ItemId = offered[0].Id;
        if (offered.Count > 1) row.Offer2ItemId = offered[1].Id;
        if (offered.Count > 2) row.Offer3ItemId = offered[2].Id;
        db.GameRewardSelections.Add(row);
        db.PlayerSettings.Add(new PlayerSettingEntity
        {
            PlayerId = me,
            Key = ClaimKey(tier.Id),
            Value = DateTime.UtcNow.ToString("O"),
        });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // (PlayerId, Key) is unique: the same claim arrived twice.
            return Ok(Array.Empty<object>());
        }
        return Ok(new[] { GameRewards.GameRewardsController.ToWire(row, offered.ToDictionary(i => i.Id)) });
    }

    public sealed class ClaimRequest
    {
        public int ReferralRewardId { get; set; }
    }
}

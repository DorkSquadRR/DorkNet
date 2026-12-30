using System.Threading.RateLimiting;

namespace DorkNet.Server.Services;

/// <summary>The game itself says when a player has earned a reward box or a
/// "choose a reward" after a match, and the server can't check that. So it
/// only believes it so many times an hour: more than anybody can play, far too
/// few to be worth cheating for.</summary>
public sealed class GameRewardLimit : IDisposable
{
    public const int PerHour = 20;

    private readonly PartitionedRateLimiter<long> _limiter = PartitionedRateLimiter.Create<long, long>(player =>
        RateLimitPartition.GetSlidingWindowLimiter(player, _ => new()
        {
            PermitLimit = PerHour, Window = TimeSpan.FromHours(1), SegmentsPerWindow = 12, QueueLimit = 0,
        }));

    public bool Allows(long playerId)
    {
        using var lease = _limiter.AttemptAcquire(playerId);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

using System.Threading.RateLimiting;

namespace DorkNet.Server.Services;

/// <summary>The game itself says when a player has earned a reward box or a
/// "choose a reward" after a match, and the server can't check that. So it
/// only believes it so many times an hour: more than anybody can play, far too
/// few to be worth cheating for.</summary>
public sealed class GameRewardLimit : IDisposable
{
    public const int PerHour = 20;

    private readonly PartitionedRateLimiter<(long Player, string Of)> _limiter = PartitionedRateLimiter.Create<(long Player, string Of), (long, string)>(player =>
        RateLimitPartition.GetSlidingWindowLimiter(player, _ => new()
        {
            PermitLimit = PerHour, Window = TimeSpan.FromHours(1), SegmentsPerWindow = 12, QueueLimit = 0,
        }));

    /// <param name="of">What is counted; each has its own twenty.</param>
    public bool Allows(long playerId, string of = "rewards")
    {
        using var lease = _limiter.AttemptAcquire((playerId, of));
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>Profile → Edit → Account Settings: the @name, the password, and
/// deleting the account.</summary>
public sealed class AccountSettings2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_taken_name_is_refused_and_changes_nothing()
    {
        using var ann = await TestPlayer.SignInAsync(factory);
        using var ben = await TestPlayer.SignInAsync(factory);
        var taken = await PlayerAsync(ann.Id, p => p.Username);
        var before = await PlayerAsync(ben.Id, p => p.Username);
        await ben.FormAsync(HttpMethod.Put, "accounts", "account/me/displayname", ("displayName", "Benny"));

        foreach (var name in new[] { taken, taken.ToUpperInvariant() })
        {
            var refused = await RenameAsync(ben, name);
            Assert.False(refused.Success);
            Assert.Equal($"@{name} is already taken.", refused.Error);
        }
        foreach (var name in new[] { "x", "two words", new string('n', 51) })
            Assert.False((await RenameAsync(ben, name)).Success);
        Assert.Equal(before, await PlayerAsync(ben.Id, p => p.Username));

        var free = $"Ben_{Guid.NewGuid():N}"[..20];
        Assert.True((await RenameAsync(ben, free)).Success);
        Assert.Equal((free, "Benny"), await PlayerAsync(ben.Id, p => new ValueTuple<string, string>(p.Username, p.DisplayName)));
    }

    [Fact]
    public async Task A_deleted_account_stays_for_30_days_and_signing_in_keeps_it()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        Assert.Equal(200, (await player.SendAsync(HttpMethod.Delete, "accounts", "account/me", null)).Status);
        Assert.Equal(0, await DeleteDueAsync(DateTime.UtcNow.AddDays(29)));

        await InScopeAsync(s => s.GetRequiredService<AccountDeletionService>().KeepAsync(player.Id));
        Assert.Equal(0, await DeleteDueAsync(DateTime.UtcNow.AddDays(31)));
        Assert.Null(await PlayerAsync(player.Id, p => p.DeletionRequestedAt));

        // A game that is still running can't take it back: not by renewing its
        // session, and not with a sign-in for another device.
        var refresh = string.Empty;
        await InScopeAsync(s =>
        {
            refresh = s.GetRequiredService<AuthService>().GenerateTokenPair(player.Id).RefreshToken;
            return Task.CompletedTask;
        });
        var prepared = (await player.FormAsync(HttpMethod.Post, "accounts", "account/me/createlogintoken")).Body.GetString();
        Assert.Equal(200, (await player.SendAsync(HttpMethod.Delete, "accounts", "account/me", null)).Status);
        Assert.Equal(400, (await player.FormAsync(HttpMethod.Post, "auth", "connect/token",
            ("grant_type", "refresh_token"), ("refresh_token", refresh))).Status);
        Assert.Equal(400, (await player.FormAsync(HttpMethod.Post, "auth", "connect/token",
            ("grant_type", "login_token"), ("account_id", player.Id), ("login_token", prepared))).Status);
        Assert.Equal(401, (await player.FormAsync(HttpMethod.Post, "accounts", "account/me/createlogintoken")).Status);
        Assert.NotNull(await PlayerAsync(player.Id, p => p.DeletionRequestedAt));

        // Signing in does, and then the session can be renewed again.
        var device = await PlayerAsync(player.Id, p => p.DeviceId);
        Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "auth", "connect/token",
            ("grant_type", "cached_login"), ("account_id", player.Id.ToString()), ("device_id", device))).Status);
        Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "auth", "connect/token",
            ("grant_type", "refresh_token"), ("refresh_token", refresh))).Status);
        Assert.Null(await PlayerAsync(player.Id, p => p.DeletionRequestedAt));
    }

    [Fact]
    public async Task After_30_days_everything_personal_is_gone()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var (dorm, copy) = (0L, 0L);
        await InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<DorkNetDbContext>();
            var home = new RoomEntity { Name = $"Dorm{player.Id}", CreatorPlayerId = player.Id, IsDormRoom = true, IsAGRoom = false };
            var clone = new RoomEntity { Name = $"Copy{player.Id}", CreatorPlayerId = player.Id, IsAGRoom = true };
            db.AddRange(home, clone,
                new ItemWishlistEntity { PlayerId = player.Id, ItemKey = "a" },
                new ExternalLoginEntity { PlayerId = player.Id, Issuer = "https://id.example.com", Subject = $"{player.Id}" });
            await db.SaveChangesAsync();
            (dorm, copy) = (home.Id, clone.Id);
        });
        Assert.Equal(200, (await player.SendAsync(HttpMethod.Delete, "accounts", "account/me", null)).Status);
        Assert.InRange(await DeleteDueAsync(DateTime.UtcNow.AddDays(31)), 1, int.MaxValue);

        await InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<DorkNetDbContext>();
            Assert.False(await db.Players.AnyAsync(p => p.Id == player.Id));
            Assert.False(await db.ItemWishlists.AnyAsync(w => w.PlayerId == player.Id));
            Assert.False(await db.ExternalLogins.AnyAsync(l => l.PlayerId == player.Id));
            Assert.Equal(1, (await db.Rooms.SingleAsync(r => r.Id == dorm)).State);
            // A copy of a built-in room must not become the original.
            var left = await db.Rooms.SingleAsync(r => r.Id == copy);
            Assert.Equal((PlayerService.SystemAccountId, false, 0), (left.CreatorPlayerId, left.IsAGRoom, left.State));
        });
    }

    private static async Task<(bool Success, string? Error)> RenameAsync(TestPlayer player, string name)
    {
        var answer = await player.FormAsync(HttpMethod.Put, "accounts", "account/me/username", ("username", name));
        Assert.Equal(200, answer.Status);
        return (answer.Body.GetProperty("success").GetBoolean(), answer.Body.GetProperty("error").GetString());
    }

    private async Task<int> DeleteDueAsync(DateTime now)
    {
        var deleted = 0;
        await InScopeAsync(async s => deleted = await s.GetRequiredService<AccountDeletionService>().DeleteDueAsync(now));
        return deleted;
    }

    private async Task<T> PlayerAsync<T>(long id, Func<PlayerEntity, T> read)
    {
        T value = default!;
        await InScopeAsync(async s => value = read(await s.GetRequiredService<DorkNetDbContext>().Players
            .AsNoTracking().SingleAsync(p => p.Id == id)));
        return value;
    }

    private async Task InScopeAsync(Func<IServiceProvider, Task> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }
}

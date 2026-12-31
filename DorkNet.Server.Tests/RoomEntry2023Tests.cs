using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>Who gets into a room: bans, the "Support Walk / Teleport / Screens"
/// and junior settings.</summary>
public sealed class RoomEntry2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_banned_player_stays_out_whichever_way_they_come()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner.Id);
        Assert.Equal(MatchmakingError.Success, await JoinAsync(guest, $"matchmake/room/{room}"));
        Assert.Equal(MatchmakingError.Success, await JoinAsync(owner, $"matchmake/room/{room}"));

        await BanAsync(owner, room, guest.Id, 0);
        Assert.Equal(MatchmakingError.BannedFromRoom, await JoinAsync(guest, $"matchmake/room/{room}"));
        Assert.Equal(MatchmakingError.BannedFromRoom, await JoinAsync(guest, $"matchmake/player/{owner.Id}"));
        Assert.Equal(MatchmakingError.Success, await JoinAsync(owner, $"matchmake/room/{room}"));

        Assert.Equal(200, (await owner.FormAsync(HttpMethod.Delete, "rooms", $"rooms/{room}/bans/{guest.Id}", ("banMask", "0"))).Status);
        Assert.Equal(MatchmakingError.Success, await JoinAsync(guest, $"matchmake/room/{room}"));
    }

    [Fact]
    public async Task A_ban_reaches_the_other_rooms_that_were_ticked()
    {
        using var staff = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var created = await RoomAsync(staff.Id);
        var createdToo = await RoomAsync(staff.Id);
        var coOwned = await RoomAsync(other.Id, (staff.Id, RoomRoleRules.StoredCoOwner));
        var moderated = await RoomAsync(other.Id, (staff.Id, RoomRoleRules.StoredModerator));
        // Nobody bans their equals, wherever the ban was made.
        var friendly = await RoomAsync(other.Id, (staff.Id, RoomRoleRules.StoredModerator), (guest.Id, RoomRoleRules.StoredModerator));
        var strange = await RoomAsync(other.Id);

        await BanAsync(staff, created, guest.Id, 0);
        Assert.Equal([created], await BannedFromAsync(guest.Id));
        await BanAsync(staff, created, guest.Id, 4);
        Assert.Equal([created, createdToo], await BannedFromAsync(guest.Id));
        await BanAsync(staff, created, guest.Id, 7);
        Assert.Equal([created, createdToo, coOwned, moderated], await BannedFromAsync(guest.Id));
        Assert.DoesNotContain(friendly, await BannedFromAsync(guest.Id));
        Assert.DoesNotContain(strange, await BannedFromAsync(guest.Id));

        Assert.Equal(200, (await staff.FormAsync(HttpMethod.Delete, "rooms", $"rooms/{created}/bans/{guest.Id}", ("banMask", "2"))).Status);
        Assert.Equal([createdToo, moderated], await BannedFromAsync(guest.Id));
    }

    [Fact]
    public async Task The_owner_decides_how_guests_may_play()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        using var builder = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner.Id, (builder.Id, RoomRoleRules.StoredCoOwner));

        async Task<MatchmakingError> As(int device, int movement, bool bypass = false)
        {
            await InDbAsync(async db =>
            {
                await PlayerDevice.RememberClassAsync(db, guest.Id, device);
                await PlayerDevice.RememberClassAsync(db, builder.Id, device);
            });
            Assert.Equal(200, (await guest.FormAsync(HttpMethod.Put, "match", "player/vrmovementmode", ("vrMovementMode", $"{movement}"))).Status);
            Assert.Equal(MatchmakingError.Success, await JoinAsync(builder, $"matchmake/room/{room}"));
            return await JoinAsync(guest, $"matchmake/room/{room}", ("BypassMovementModeRestriction", $"{bypass}"));
        }

        await SetAsync(room, r => r.SupportsScreens = false);
        Assert.Equal(MatchmakingError.DeviceClassNotSupportedByRoomOwner, await As(device: 2, movement: 0));
        Assert.Equal(MatchmakingError.Success, await As(device: 1, movement: 0));

        await SetAsync(room, r => (r.SupportsScreens, r.SupportsWalkVR) = (true, false));
        Assert.Equal(MatchmakingError.Success, await As(device: 2, movement: 0));
        Assert.Equal(MatchmakingError.MovementModeNotSupportedByRoomOwner, await As(device: 5, movement: 0));
        Assert.Equal(MatchmakingError.Success, await As(device: 5, movement: 0, bypass: true));
        Assert.Equal(MatchmakingError.Success, await As(device: 5, movement: 1));

        await SetAsync(room, r => r.SupportsTeleportVR = false);
        Assert.Equal(MatchmakingError.DeviceClassNotSupportedByRoomOwner, await As(device: 5, movement: 1, bypass: true));

        await SetAsync(room, r => r.AllowsJuniors = false);
        await InDbAsync(db => db.Players.Where(p => p.Id == guest.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsJunior, true)));
        Assert.Equal(MatchmakingError.JuniorNotAllowed, await As(device: 2, movement: 0));
    }

    [Fact]
    public async Task Signing_in_tells_the_others_what_you_play_on()
    {
        using var ann = await TestPlayer.SignInAsync(factory);
        using var ben = await TestPlayer.SignInAsync(factory);
        var refresh = string.Empty;
        await InScopeAsync(s =>
        {
            refresh = s.GetRequiredService<AuthService>().GenerateTokenPair(ann.Id).RefreshToken;
            return Task.CompletedTask;
        });
        Assert.Equal(200, (await ann.FormAsync(HttpMethod.Post, "auth", "connect/token",
            ("grant_type", "refresh_token"), ("refresh_token", refresh), ("device_class", "5"))).Status);

        var seen = await ben.SendAsync(HttpMethod.Get, "match", $"player?id={ann.Id}", null);
        Assert.Equal(5, seen.Body[0].GetProperty("deviceClass").GetInt32());
    }

    private static async Task<MatchmakingError> JoinAsync(TestPlayer player, string path, params (string, object?)[] fields)
    {
        var answer = await player.FormAsync(HttpMethod.Post, "match", path, fields);
        Assert.Equal(200, answer.Status);
        return (MatchmakingError)answer.Body.GetProperty("errorCode").GetInt32();
    }

    private static async Task BanAsync(TestPlayer staff, long room, long player, int mask) =>
        Assert.Equal(200, (await staff.FormAsync(HttpMethod.Post, "rooms", $"rooms/{room}/bans",
            ("banMask", $"{mask}"), ("id", $"{player}"))).Status);

    private async Task<List<long>> BannedFromAsync(long player)
    {
        List<long> rooms = [];
        await InDbAsync(async db => rooms = await db.RoomBans.Where(b => b.BannedPlayerId == player)
            .Select(b => b.RoomId).Order().ToListAsync());
        return rooms;
    }

    private async Task<long> RoomAsync(long owner, params (long Player, int Role)[] staff)
    {
        var id = 0L;
        await InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<DorkNetDbContext>();
            var room = new RoomEntity
            {
                Name = $"Entry{Guid.NewGuid():N}"[..20],
                CreatorPlayerId = owner,
                Accessibility = 1,
                IsAGRoom = false,
                LocationReplicationId = "76d98498-60a1-430c-ab76-b54a29b7a163",
            };
            db.Rooms.Add(room);
            await db.SaveChangesAsync();
            db.RoomRoles.AddRange(staff.Select(x => new RoomRoleEntity { RoomId = room.Id, PlayerId = x.Player, Role = x.Role, Accepted = true }));
            await db.SaveChangesAsync();
            id = room.Id;
        });
        return id;
    }

    private Task SetAsync(long room, Action<RoomEntity> change) => InDbAsync(async db =>
    {
        change(await db.Rooms.SingleAsync(r => r.Id == room));
        await db.SaveChangesAsync();
    });

    private Task InDbAsync(Func<DorkNetDbContext, Task> work) => InScopeAsync(s => work(s.GetRequiredService<DorkNetDbContext>()));

    private async Task InScopeAsync(Func<IServiceProvider, Task> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }
}

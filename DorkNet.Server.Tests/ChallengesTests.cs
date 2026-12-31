using System.Text.Json;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>The daily and the weekly challenges on the watch: what they ask
/// for, how far a player is and what finishing them gives.</summary>
public sealed class ChallengesTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string GiftReceived = "31";

    [Fact]
    public void Every_week_has_other_challenges_the_game_can_count()
    {
        var sunday = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
        var week = WeeklyChallengeCatalog.WeekOf(sunday);
        Assert.Equal(week, WeeklyChallengeCatalog.WeekOf(sunday.AddDays(7).AddTicks(-1)));
        Assert.Equal(week + 1, WeeklyChallengeCatalog.WeekOf(sunday.AddDays(7)));
        Assert.Equal(sunday, WeeklyChallengeCatalog.StartOf(week));
        // A year on it is another number: progress must not count twice.
        Assert.Equal(week + 52, WeeklyChallengeCatalog.WeekOf(sunday.AddDays(364)));

        for (var w = week; w < week + 40; w++)
        {
            var list = WeeklyChallengeCatalog.ForWeek(w);
            Assert.Equal([0, 1, 2, 3, 4], list.Select(c => c.Index));
            Assert.Equal(5, list.Select(c => c.Name).Distinct().Count());
            Assert.NotEqual(list.Select(c => c.Name), WeeklyChallengeCatalog.ForWeek(w + 1).Select(c => c.Name));
            Assert.All(list, c =>
            {
                var root = JsonDocument.Parse(c.Config).RootElement;
                Assert.Equal((1, 0), (root.GetProperty("ct").GetInt32(), root.GetProperty("cc").GetInt32()));
                // The number in the text is the number that is counted.
                Assert.Contains(root.GetProperty("t").GetInt32() is var t and > 1 ? $" {t} " : " a ", c.Name);
                Assert.Equal(6, Assert.Single(root.GetProperty("ctc").EnumerateArray()).GetProperty("wc")[0].GetProperty("ct").GetInt32());
            });
        }
    }

    [Fact]
    public async Task Weekly_progress_is_kept_and_three_finished_ones_give_one_gift_box()
    {
        var (server, hub) = CapturingHubContext.Attach(factory);
        await using var _ = server;
        using var player = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        using var other = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        var week = await WeekAsync(player);
        Assert.False(Prop(week, "CompletedRequired").GetBoolean());
        var ids = Prop(week, "Challenges").EnumerateArray().Select(c => Prop(c, "ChallengeId").GetInt32()).ToArray();
        Assert.Equal(5, ids.Length);

        // One more game, sent the way the client does: the whole config.
        Assert.Equal(200, await SendAsync(player, 0, Counted(week, 0, 2), false));
        Assert.Equal(200, await SendAsync(player, 0, Counted(week, 0, 1), false)); // an old report coming late
        Assert.Equal((2, false), StateOf(await WeekAsync(player), 0));
        Assert.Equal((0, false), StateOf(await WeekAsync(other), 0));

        Assert.Equal(200, await SendAsync(player, 0, Counted(week, 0, 9), true));
        Assert.Equal(200, await SendAsync(player, 1, null, true));
        Assert.False(Prop(await WeekAsync(player), "CompletedRequired").GetBoolean());
        Assert.Empty(Boxes());
        Assert.Equal(200, await SendAsync(player, 3, null, true));
        Assert.Equal(200, await SendAsync(player, 4, null, true));
        week = await WeekAsync(player);
        Assert.True(Prop(week, "CompletedRequired").GetBoolean());
        Assert.False(Prop(await WeekAsync(other), "CompletedRequired").GetBoolean());
        // The client goes by the config's own "finished", not by Complete.
        Assert.Equal([true, true, false, true, true], Prop(week, "Challenges").EnumerateArray()
            .Select(c => JsonDocument.Parse(Prop(c, "Config").GetString()!).RootElement.TryGetProperty("c", out var done) && done.GetBoolean()));

        // The box holds what the page showed, and is given once.
        var box = Assert.Single(Boxes());
        var shown = Prop(week, "Gift");
        Assert.NotEqual("", Prop(shown, "AvatarItemDesc").GetString());
        Assert.Equal(Prop(shown, "AvatarItemDesc").GetString(), Prop(box, "AvatarItemDescOrHairDyeDesc").GetString());
        Assert.Equal((250, 0), (Prop(box, "Xp").GetInt32(), Prop(box, "Currency").GetInt32()));

        // Somebody who has the item gets the tokens the page speaks of.
        var item = await factory.DbAsync(db => db.StoreItems.SingleAsync(i => i.Id == Prop(shown, "GiftDropId").GetInt32()));
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<StoreService>().GiveAsync(other.Id, item.Slug);
        for (var i = 0; i < 3; i++) Assert.Equal(200, await SendAsync(other, i, null, true));
        var tokens = await factory.DbAsync(db => db.GiftPackages.SingleAsync(g => g.RecipientPlayerId == other.Id));
        Assert.Equal((2, 250, 250, 0L), (tokens.CurrencyType, tokens.Currency, tokens.Xp, tokens.SourceStoreItemId));
        Assert.Equal("gift of 250 tokens", Prop(week, "FallbackGiftName").GetString());

        // A game that went on over midnight still counts, older ones don't.
        var now = Prop(week, "ChallengeMapId").GetInt32();
        Assert.Equal(200, await ReportAsync(player, now - 1, (now - 1) * 10, null, false));
        Assert.Equal(404, await ReportAsync(player, now - 2, (now - 2) * 10, null, true));
        Assert.Equal(404, await ReportAsync(player, now, now * 10 + 7, null, true));

        Task<int> SendAsync(TestPlayer who, int index, string? config, bool complete) =>
            ReportAsync(who, ids[index] / 10, ids[index], config, complete);
        List<JsonElement> Boxes() => hub.To(CapturingHubContext.PlayerGroup(player.Id)).Where(f => f.Id == GiftReceived).Select(f => f.Msg).ToList();
    }

    [Fact]
    public async Task An_admins_own_weekly_challenges_stay_until_they_are_taken_away()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        const string anything = """{"ct":1,"ctc":[{"ct":0}],"t":4,"cc":0}""";
        try
        {
            Assert.False((await SetAsync(new WeeklyChallengeTemplate(0, "Do four things", anything, "", ""))).Automatic);
            var only = Assert.Single(Prop(await WeekAsync(player), "Challenges").EnumerateArray());
            Assert.Equal("Do four things", Prop(only, "Description").GetString()); // what the watch shows
            Assert.Equal(anything, Prop(only, "Config").GetString());
            // With fewer than three, all of them are enough.
            Assert.Equal(200, await ReportAsync(player, Prop(only, "ChallengeId").GetInt32() / 10, Prop(only, "ChallengeId").GetInt32(), null, true));
            Assert.True(Prop(await WeekAsync(player), "CompletedRequired").GetBoolean());

            // What the admin panel saved before anybody chose anything.
            Assert.True((await SetAsync(new(0, "Play 3 Rec Room Originals", anything, "", ""),
                new(1, "Cheer 5 Players", anything, "", ""), new(2, "Visit 5 Rooms", anything, "", ""))).Automatic);
        }
        finally
        {
            Assert.True((await SetAsync()).Automatic);
        }
        Assert.Equal(5, Prop(await WeekAsync(player), "Challenges").GetArrayLength());

        async Task<WeeklyChallengeSettings> SetAsync(params WeeklyChallengeTemplate[] own)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ServerSettingsService>().SetWeeklyChallengesAsync(own, null);
        }
    }

    // The 2023 client reports to the second one, older ones to the first.
    [Theory]
    [InlineData("api/players/v2/objectives"), InlineData("api/storefronts/v1/objectives")]
    public async Task Daily_progress_is_a_count_and_starts_over_the_next_day_without_a_reward(string finished)
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await ClearAsync();
        await UpdateAsync(1, false);
        await UpdateAsync(2, false);
        Assert.Equal((2f, false), await StateAsync());
        await UpdateAsync(3, true);
        Assert.Equal((3f, true), await StateAsync());

        var before = await TokensAsync();
        await FinishAsync(10);
        await FinishAsync(10);
        Assert.Equal(before + 25, await TokensAsync());

        // Reported by two requests or more at once.
        await Task.WhenAll(FinishAsync(11), FinishAsync(11), FinishAsync(11));
        Assert.Equal(before + 50, await TokensAsync());
        before += 25;

        // Midnight where the player lives, on the same UTC day.
        await BackdateAsync();
        var cleared = await ClearAsync();
        Assert.False(Prop(cleared, "IsCompleted").GetBoolean());
        Assert.Null(await StateAsync());
        Assert.Equal(before + 25, await TokensAsync());
        await FinishAsync(10);
        Assert.Equal(before + 50, await TokensAsync());

        // Clearing again and again earns nothing more.
        await BackdateAsync();
        await ClearAsync();
        await FinishAsync(10);
        Assert.Equal(before + 50, await TokensAsync());

        async Task UpdateAsync(int count, bool done) => Assert.Equal(200, (await player.JsonAsync(HttpMethod.Post, "api",
            "api/objectives/v1/updateobjective", new { Group = 0, Index = 1, Progress = (float)count, VisualProgress = (float)count, IsCompleted = done })).Status);
        async Task<JsonElement> ClearAsync() => (await player.JsonAsync(HttpMethod.Post, "api", "api/objectives/v1/cleargroup", new { Group = 0 })).Body;
        async Task FinishAsync(int type) => Assert.Equal(200, (await player.JsonAsync(HttpMethod.Post, "api",
            finished, new[] { new { objectiveType = type, additionalXp = 0, inParty = false, completionPercentage = 1f } })).Status);
        async Task<(float, bool)?> StateAsync() => Prop((await player.GetAsync("api", "api/objectives/v1/myprogress")).Body, "Objectives")
            .EnumerateArray().Where(o => Prop(o, "Group").GetInt32() == 0)
            .Select(o => ((float, bool)?)(Prop(o, "Progress").GetSingle(), Prop(o, "IsCompleted").GetBoolean())).SingleOrDefault();
        async Task<long> TokensAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<LevelService>().GetBalanceAsync(player.Id, 2);
        }
        Task BackdateAsync() => factory.DbAsync(db => db.ObjectiveProgress.Where(o => o.PlayerId == player.Id && o.Key == "group:0")
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.ClearedAt, o => o.ClearedAt!.Value.AddHours(-3))));
    }

    [Fact]
    public async Task Of_reports_at_the_same_moment_the_highest_count_stays()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        for (var round = 0; round < 5; round++)
        {
            var most = (round + 1) * 10;
            await Task.WhenAll(Enumerable.Range(most - 7, 8).Reverse().Select(async count => Assert.Equal(200,
                (await player.JsonAsync(HttpMethod.Post, "api", "api/objectives/v1/updateobjective",
                    new { Group = 0, Index = 2, Progress = (float)count, VisualProgress = (float)count, IsCompleted = false })).Status)));
            Assert.Equal(most, await factory.DbAsync(db => db.ObjectiveProgress
                .Where(o => o.PlayerId == player.Id && o.Key == "obj:0:2").Select(o => o.Progress).SingleAsync()));
        }
    }

    [Fact]
    public async Task Every_day_of_the_week_has_three_challenges_of_its_own()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var days = Prop((await player.GetAsync("api", "api/config/v2")).Body, "DailyObjectives").EnumerateArray()
            .Select(d => d.EnumerateArray().Select(o => (Prop(o, "type").GetInt32(), Prop(o, "score").GetInt32())).ToList()).ToList();
        Assert.Equal(7, days.Count);
        Assert.All(days, d => Assert.Equal(3, d.Select(o => o.Item1).Distinct().Count()));
        Assert.All(days.SelectMany(d => d), o => Assert.InRange(o.Item2, 1, 20));
        Assert.Equal(7, days.Select(d => string.Join(',', d)).Distinct().Count());
    }

    private static async Task<JsonElement> WeekAsync(TestPlayer player) => (await player.GetAsync("api", "api/challenge/v2/getCurrent")).Body;

    private static async Task<int> ReportAsync(TestPlayer player, int week, int challenge, string? config, bool complete) =>
        (await player.JsonAsync(HttpMethod.Post, "api", "api/challenge/v2/updateProgress",
            // The client writes every value of this body as text.
            new { ChallengeMapId = $"{week}", ChallengeId = $"{challenge}", Config = config ?? "", Complete = $"{complete}" })).Status;

    private static string Counted(JsonElement week, int index, int count) =>
        Prop(Prop(week, "Challenges")[index], "Config").GetString()!.Replace("\"cc\":0", $"\"cc\":{count}");

    private static (int, bool) StateOf(JsonElement week, int index)
    {
        var challenge = Prop(week, "Challenges")[index];
        return (JsonDocument.Parse(Prop(challenge, "Config").GetString()!).RootElement.GetProperty("cc").GetInt32(), Prop(challenge, "Complete").GetBoolean());
    }
}

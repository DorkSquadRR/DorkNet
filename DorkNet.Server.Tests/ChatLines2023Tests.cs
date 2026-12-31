using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Tests;

/// <summary>The lines nobody typed: a chat that was started, and who joined or
/// left it. The game cannot show a chat that has no message at all.</summary>
public sealed class ChatLines2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_new_chat_opens_with_one_line_and_bothers_nobody()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);

        var id = await StartAsync(me, ann.Id);
        var line = Assert.Single(await MessagesAsync(me, id));
        Assert.Equal((-5, $"Player <@U{me.Id}> started a chat"), line);
        Assert.Equal(id, await StartAsync(me, ann.Id));
        Assert.Single(await MessagesAsync(me, id));

        Assert.Single((await me.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray());
        Assert.Empty((await ann.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray());
        Assert.Equal(0, (await ann.SendAsync(HttpMethod.Get, "chat", "thread/unreadcount", null)).Body.GetInt32());

        await SayAsync(me, id, "Hi");
        // Their own words are nothing new to the one who wrote them.
        var mine = Assert.Single((await me.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray());
        Assert.Equal(mine.GetProperty("latestMessage").GetProperty("chatMessageId").GetInt64(), mine.GetProperty("lastReadMessageId").GetInt64());
        Assert.Single((await ann.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray());
        Assert.Equal(1, (await ann.SendAsync(HttpMethod.Get, "chat", "thread/unreadcount", null)).Body.GetInt32());
    }

    [Fact]
    public async Task A_message_taken_back_is_gone_for_everybody()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        var id = await StartAsync(me, ann.Id);
        await SayAsync(me, id, "Hi");
        await SayAsync(me, id, "Oops");
        var oops = Assert.Single((await ann.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray())
            .GetProperty("latestMessage").GetProperty("chatMessageId").GetInt64();

        Task<int> ModerateAsync(TestPlayer by, string state) => Result(by.FormAsync(
            HttpMethod.Put, "chat", $"thread/message/{oops}/moderate", ("moderationState", state)));
        static async Task<int> Result(Task<(int Status, JsonElement Body)> answer) => (await answer).Body.GetInt32();
        Assert.Equal(3, await ModerateAsync(ann, "MarkedForDelete"));
        Assert.Equal(0, await ModerateAsync(me, "MarkedForDelete"));

        Assert.Equal("Hi", (await MessagesAsync(ann, id))[^1].Item2);
        var latest = Assert.Single((await ann.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray())
            .GetProperty("latestMessage");
        Assert.NotEqual(oops, latest.GetProperty("chatMessageId").GetInt64());
        Assert.Equal(0, latest.GetProperty("moderationState").GetInt32());
    }

    [Fact]
    public async Task A_group_reads_who_joined_and_who_left()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        using var ben = await TestPlayer.SignInAsync(factory);
        using var cleo = await TestPlayer.SignInAsync(factory);

        var id = await StartAsync(me, ann.Id, ben.Id);
        await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/member/{cleo.Id}", null);
        await ben.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/leave", null);

        Assert.Equal(
        [
            (-5, $"Player <@U{me.Id}> started a chat"),
            (-5, $"Player <@U{cleo.Id}> joined"),
            (-5, $"Player <@U{ben.Id}> left"),
        ], await MessagesAsync(me, id));
        Assert.Equal(7, (await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/member/{ben.Id}", null)).Body.GetInt32());
        // Not what was written before their time.
        Assert.Equal($"Player <@U{cleo.Id}> joined", (await MessagesAsync(cleo, id))[0].Item2);
    }

    [Fact]
    public async Task What_was_written_before_somebody_joined_stays_hidden_from_them()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        using var ben = await TestPlayer.SignInAsync(factory);
        using var cleo = await TestPlayer.SignInAsync(factory);
        var id = await StartAsync(me, ann.Id, ben.Id);
        await SayAsync(me, id, "Between us");
        await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/member/{cleo.Id}", null);
        // The line about joining is taken down, so nothing is left to read.
        await factory.DbAsync(db => db.ChatMessages.Where(c => c.Body == $"Player <@U{cleo.Id}> joined").ExecuteDeleteAsync());

        Assert.Empty((await cleo.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.EnumerateArray());
        Assert.Equal((-5, $"Player <@U{me.Id}> started a chat"), Assert.Single(await MessagesAsync(cleo, id)));
        Assert.Contains((await MessagesAsync(me, id)), line => line.Item2 == "Between us");
    }

    [Fact]
    public async Task A_chat_between_two_takes_a_third()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        using var ben = await TestPlayer.SignInAsync(factory);

        var id = await StartAsync(me, ann.Id);
        await SayAsync(me, id, "Just us");
        await me.FormAsync(HttpMethod.Put, "chat", $"thread/{id}/favorite", ("favorite", "True"));
        Assert.Equal(0, (await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/member/{ben.Id}", null)).Body.GetInt32());
        Assert.Equal(4, (await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/member/{ann.Id}", null)).Body.GetInt32());

        var thread = (await ann.SendAsync(HttpMethod.Get, "chat", $"thread/{id}?messageCount=50", null)).Body;
        Assert.Equal(new[] { me.Id, ann.Id, ben.Id }.Order(),
            thread.GetProperty("playerIds").EnumerateArray().Select(p => p.GetInt64()).Order());
        Assert.Equal(3, (await MessagesAsync(ann, id)).Count);
        Assert.Equal((-5, $"Player <@U{ben.Id}> joined"), Assert.Single(await MessagesAsync(ben, id)));
        Assert.True((await me.SendAsync(HttpMethod.Get, "chat", $"thread/{id}?messageCount=50", null))
            .Body.GetProperty("isFavorited").GetBoolean());

        // The two of them alone are another chat now.
        Assert.NotEqual(id, await StartAsync(me, ann.Id));
    }

    [Fact]
    public async Task Leaving_a_chat_between_two_hides_it_until_somebody_writes()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        async Task<int> ListedAsync(TestPlayer who) =>
            (await who.SendAsync(HttpMethod.Get, "chat", "thread", null)).Body.GetArrayLength();

        var id = await StartAsync(me, ann.Id);
        await SayAsync(ann, id, "Hi");
        Assert.Equal(0, (await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/leave", null)).Body.GetInt32());
        Assert.Equal((0, 1), (await ListedAsync(me), await ListedAsync(ann)));
        Assert.Equal(0, (await me.SendAsync(HttpMethod.Get, "chat", "thread/unreadcount", null)).Body.GetInt32());

        await SayAsync(ann, id, "Still there?");
        Assert.Equal(1, await ListedAsync(me));

        await me.SendAsync(HttpMethod.Post, "chat", $"thread/{id}/leave", null);
        Assert.Equal(id, await StartAsync(me, ann.Id));
        Assert.Equal(1, await ListedAsync(me));
    }

    private static Task SayAsync(TestPlayer who, long id, string text) =>
        who.FormAsync(HttpMethod.Post, "chat", $"thread/{id}",
            ("messageContents", JsonSerializer.Serialize(new { Type = 0, Version = 1, Data = text })));

    private static async Task<long> StartAsync(TestPlayer me, params long[] others) =>
        (await me.FormAsync(HttpMethod.Post, "chat", "thread/withmembers",
            [.. others.Select(o => ("ids", $"{o}")), ("messageCount", "50")]))
        .Body.GetProperty("chatThreadId").GetInt64();

    private static async Task<List<(int, string?)>> MessagesAsync(TestPlayer me, long id) =>
        (await me.SendAsync(HttpMethod.Get, "chat", $"thread/{id}?messageCount=50", null))
        .Body.GetProperty("messages").EnumerateArray()
        .Select(m => (m.GetProperty("senderPlayerId").GetInt32(),
            JsonDocument.Parse(m.GetProperty("contents").GetString()!).RootElement.GetProperty("Data").GetString()))
        .ToList();
}

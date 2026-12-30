// Players, by their account id: who they are, chat, report. For every menu that
// shows one.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <param name="Account">The game's own account, for what it wants handed over.</param>
internal sealed record OldPlayer(long Id, string Name, string Username, string? Picture, string? Banner, bool Junior, object Account);

internal static class OldPlayers
{
    private const int AtOnce = 20;
    private const int FromProfile = 11; // the game counts where chats are opened from
    private static readonly Dictionary<long, OldAnswer> Asked = new();
    private static readonly Dictionary<long, OldPlayer?> Known = new();

    /// <summary>My own account id.</summary>
    public static long Me => Convert.ToInt64(OldGame.Static("OPMAPIOEIFG", "GGAEMNHEHLO"));

    /// <summary>A player by id; null while loading and when there is no such
    /// player. Ask again as often as you like.</summary>
    public static OldPlayer? Find(long id) => Find(id, out _);

    public static OldPlayer? Find(long id, out bool loading)
    {
        loading = false;
        if (Known.TryGetValue(id, out var player)) return player;
        loading = true;
        if (!Asked.TryGetValue(id, out var answer))
        {
            // The rest when it's their turn: a long list would be a burst of requests.
            if (Asked.Count < AtOnce) Asked[id] = new OldAnswer(OldGame.Static("OPMAPIOEIFG", "EJPJEPOLEEA", (int)id)!);
            else foreach (var other in Asked.Where(a => a.Value.Done).Select(a => a.Key).ToList()) Find(other);
            return null;
        }
        if (!answer.Done) return null;
        loading = false;
        Asked.Remove(id);
        return Known[id] = answer.As(OldGame.Type("MIMFEOHELNC")) is { } account ? From(account) : null;
    }

    /// <summary>What an account of the game's says.</summary>
    public static OldPlayer From(object account)
    {
        string Read(string getter) => OldGame.Plain(OldGame.Call(account, getter)) as string ?? "";
        var (name, username) = (Read("BMNFFBBDNPK"), Read("AJILKDGJDKE"));
        return new(Convert.ToInt64(OldGame.Plain(OldGame.Call(account, "ADDIBBGJMJO"))), name.Length > 0 ? name : username, username,
            Read("EFMPMHJDJEK") is { Length: > 0 } picture ? picture : null, Read("HDLPBPJEJNC") is { Length: > 0 } banner ? banner : null,
            OldGame.Plain(OldGame.Call(account, "LPKMIECBPGC")) is true, account);
    }

    /// <summary>Opens the chat with a player: our menu, or the game's page.
    /// Tells the problem, or null when it's open.</summary>
    public static void Chat(OldWatchUi ui, long id, Action<string?> done)
    {
        if (OldMenusInGame.Has("chat")) { OldMenus.Open("chat", "with:" + id); done(null); return; }
        // The game keeps its services in a container, by their interface.
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        var chats = find.MakeGenericMethod(OldGame.Type("LCBDAJCENEE")).Invoke(container, new object?[] { null })!;
        OldWaiting.Then(ui, new OldAnswer(OldGame.Call(chats, "GMDGOPDAAAL", (int)id, FromProfile)!), answer =>
        {
            if (answer?.As(OldGame.Type("JNMKLHDFPOJ")) is not { } thread) { done(answer?.Problem is { Length: > 0 } why ? why : "The chat couldn't be opened. Try again in a moment."); return; }
            OldMenusInGame.Theirs("GoToChat", Convert.ToInt64(OldGame.Call(thread, "AABPKEDIBFM")), FromProfile, true, true);
            done(null);
        });
    }

    /// <summary>Opens the page to report a player; the old watch still has it.</summary>
    public static void Report(OldWatchUi ui, OldPlayer player)
    {
        if (ui.AnyWatch() is { } watch) OldGame.Call(watch, "ShowPlayerReportScreen", player.Account, "PlayerProfile");
    }
}

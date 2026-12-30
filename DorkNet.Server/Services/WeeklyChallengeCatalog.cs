using System.Text.Json;

namespace DorkNet.Server.Services;

/// <summary>
/// The weekly challenges DorkNet picks by itself, and how one is written for
/// the game.
///
/// A challenge's <c>Config</c> is a small JSON tree the client checks every
/// game event against (<c>RecRoom.Challenges.Runtime</c>; the keys are read in
/// <c>KNKKPKJOECD</c>, <c>DIBPPMDDLNK</c>, <c>FBMCMFEIDGP</c>, <c>APALALGOLDI</c>
/// and <c>GIDJIILCDCH</c>):
/// <list type="bullet">
///   <item><c>ct</c> 1 counts: <c>ctc</c> what to count, <c>t</c> how many,
///   <c>cc</c> how many so far.</item>
///   <item><c>ct</c> 0 is one event that must pass everything in <c>wc</c>; one that passes anything in <c>rc</c> sets the count back to 0.</item>
///   <item><c>ct</c> 6 asks for an event (<c>vs</c>), 7 for a place
///   (<c>vs</c> of <c>{"l": scene id}</c>), 9 for a yes/no value of the event
///   named <c>v</c>.</item>
/// </list>
/// The game only counts in Rec Room's own rooms, and has no events for cheers
/// or visits, so a weekly challenge can't ask for those.
/// </summary>
public static class WeeklyChallengeCatalog
{
    private const int GameEnd = 2, TaggedPlayer = 4, FlagCaptured = 10;
    private const int Activities = 4;
    private static readonly DateTime FirstSunday = new(2020, 1, 5, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Where a challenge can take place; the ids are
    /// <c>RoomSceneLocationId</c>s of the game's own rooms.</summary>
    public sealed record Place(string Name, string[] Rooms, params string[] Scenes);

    private static readonly Place Paintball = new("Paintball", ["Paintball"],
        "e122fe98-e7db-49e8-a1b1-105424b6e1f0", "a785267d-c579-42ea-be43-fec1992d1ca7",
        "ff4c6427-7079-4f59-b22a-69b089420827", "380d18b5-de9c-49f3-80f7-f4a95c1de161",
        "58763055-2dfb-4814-80b8-16fac5c85709", "65ddbb48-5a01-4e3e-972d-e5c7419e2bc3");
    private static readonly Place LaserTag = new("Laser Tag", ["LaserTag"],
        "9d6456ce-6264-48b4-808d-2d96b3d91038", "239e676c-f12f-489f-bf3a-d4c383d692c3");
    private static readonly Place Dodgeball = new("Dodgeball", ["Dodgeball"], "3d474b26-26f7-45e9-9a36-9b02847d5e6f");
    private static readonly Place Quests = new("Quests", ["GoldenTrophy", "TheRiseofJumbotron", "CrimsonCauldron", "IsleOfLostSkulls", "Crescendo"],
        "91e16e35-f48f-4700-ab8a-a1b79e50e51b", "acc06e66-c2d0-4361-b0cd-46246a4c455c",
        "949fa41f-4347-45c0-b7ac-489129174045", "7e01cfe0-820a-406f-b1b3-0a5bf575235c",
        "49cb8993-a956-43e2-86f4-1318f279b22a");
    private static readonly Place RecRoyale = new("Rec Royale", ["RecRoyaleSquads", "RecRoyaleSolos"],
        "253fa009-6e65-4c90-91a1-7137a56a267f", "b010171f-4875-4e89-baba-61e878cd41e1");
    private static readonly Place Soccer = new("Soccer", ["Soccer"], "6d5eea4b-f069-4ed0-9916-0e2f07df0d03");
    private static readonly Place Paddleball = new("Paddleball", ["Paddleball"], "d89f74fa-d51e-477a-a425-025a891dd499");
    private static readonly Place DiscGolf = new("Disc Golf", ["DiscGolfLake", "DiscGolfPropulsion"],
        "f6f7256c-e438-4299-b99e-d20bef8cf7e0", "d9378c9f-80bc-46fb-ad1e-1bed8a674f55");
    private static readonly Place Bowling = new("Bowling", ["BowlingAlley"], "ae929543-9a07-41d5-8ee9-dbbee8c36800");

    public static readonly IReadOnlyList<Place> Places =
        [Paintball, LaserTag, Dodgeball, Quests, RecRoyale, Soccer, Paddleball, DiscGolf, Bowling];

    /// <summary>What each week picks from: one line per activity, so a week
    /// never asks for the same game twice.</summary>
    private static readonly WeeklyChallengeTemplate[][] ByActivity =
    [
        [Play(3, Paintball), Tag(20, Paintball), Win(2, Paintball),
            New("Capture 3 flags in Paintball", "Any Paintball map counts.", FlagCaptured, false, Paintball, 3)],
        [Play(3, LaserTag), Tag(20, LaserTag)],
        [Play(3, Dodgeball), Win(2, Dodgeball)],
        [New("Play 2 quests", "Any quest counts, however it ends.", GameEnd, false, Quests, 2),
            New("Beat a quest", "Any quest counts.", GameEnd, true, Quests, 1)],
        [Play(3, RecRoyale), Tag(5, RecRoyale)],
        [Play(3, Soccer), Win(2, Soccer)],
        [Play(3, Paddleball), Win(2, Paddleball)],
        [Play(2, DiscGolf)],
        [Play(2, Bowling), Win(2, Bowling)],
    ];

    /// <summary>Weeks start on Sunday 00:00 UTC and are never numbered the
    /// same again, so what a player did in one can't count in another.</summary>
    public static int WeekOf(DateTime utc) => (int)Math.Floor((utc.Date - FirstSunday).TotalDays / 7) + 1;

    public static DateTime StartOf(int week) => FirstSunday.AddDays((week - 1) * 7);

    /// <summary>Five challenges for a week: one for any game, and four games
    /// that change every week.</summary>
    public static List<WeeklyChallengeTemplate> ForWeek(int week)
    {
        week = Math.Max(week, 0);
        var list = new List<WeeklyChallengeTemplate>
        {
            week % 2 == 0
                ? New("Play 5 games", "Any of Rec Room's own games counts.", GameEnd, false, null, 5)
                : New("Win 3 games", "Any of Rec Room's own games counts.", GameEnd, true, null, 3),
        };
        for (var i = 0; i < Activities; i++)
        {
            var (round, activity) = Math.DivRem(week * Activities + i, ByActivity.Length);
            var choices = ByActivity[activity];
            list.Add(choices[round % choices.Length]);
        }
        return list.Select((c, i) => c with { Index = i }).ToList();
    }

    /// <summary>The room the game's home page shows this week, and the challenge
    /// it is for: the first one that asks for a certain game. Null when none
    /// of them does.</summary>
    public static (string Room, string Challenge)? Featured(IEnumerable<WeeklyChallengeTemplate> challenges, int week)
    {
        foreach (var challenge in challenges)
            if (Places.FirstOrDefault(p => p.Scenes.Any(s => challenge.Config.Contains(s, StringComparison.OrdinalIgnoreCase))) is { } place)
                return (place.Rooms[Math.Max(week, 0) % place.Rooms.Length], challenge.Description);
        return null;
    }

    private static WeeklyChallengeTemplate Play(int times, Place place) =>
        New($"Play {times} games of {place.Name}", $"Finish {times} games. Winning isn't needed.", GameEnd, false, place, times);

    private static WeeklyChallengeTemplate Win(int times, Place place) =>
        New($"Win {times} games of {place.Name}", $"Be on the winning side {times} times.", GameEnd, true, place, times);

    private static WeeklyChallengeTemplate Tag(int times, Place place) =>
        New($"Tag {times} players in {place.Name}", "It counts over several games.", TaggedPlayer, false, place, times);

    /// <summary>The watch shows the description, not the name.</summary>
    private static WeeklyChallengeTemplate New(string name, string hint, int gameEvent, bool won, Place? place, int times) =>
        new(0, name, Config(gameEvent, won, place, times), Description: name, Tooltip: hint);

    private static string Config(int gameEvent, bool won, Place? place, int times)
    {
        var must = new List<object> { new { ct = 6, vs = new[] { gameEvent } } };
        if (won) must.Add(new { ct = 9, vs = new[] { true }, v = "won" });
        if (place is not null) must.Add(new { ct = 7, vs = place.Scenes.Select(l => new { l }) });
        return JsonSerializer.Serialize(new { ct = 1, ctc = new[] { new { ct = 0, wc = must } }, t = times, cc = 0 });
    }
}

using System.Text.Json.Serialization;

namespace DorkNet.Models.Config;

// Required keys per RecNet.RecRoomConfig.Deserialize disassembly (RVA 0x1146FA0).
// Required-throw keys: ShareBaseUrl, LevelProgressionMaps[].Level, [].RequiredXp.
// Required-object keys (GetObjectKey, accept null): ServerMaintenance,
// AutoMicMutingConfig.
//
// NOTE: the level entry uses "RequiredXp" (lowercase 'p') per the IL string
// literal — NOT "RequiredXP". A capital P here would throw KeyNotFoundException.
public class RecRoomConfig
{
    [JsonPropertyName("MessageOfTheDay")]
    public string MessageOfTheDay { get; set; } = "Welcome to the private server!";

    [JsonPropertyName("CdnBaseUri")]
    public string CdnBaseUri { get; set; } = string.Empty;

    /// <summary>The website, with <c>{0}</c> where the client puts the rest of
    /// a link (<c>LinkManager.GetAbsoluteShareUrl</c>).</summary>
    [JsonPropertyName("ShareBaseUrl")]
    public string ShareBaseUrl { get; set; } = "https://rec.net/{0}";

    [JsonPropertyName("StorefrontConfig")]
    public StorefrontConfig StorefrontConfig { get; set; } = new();

    [JsonPropertyName("RoomKeyConfig")]
    public RoomKeyConfig RoomKeyConfig { get; set; } = new();

    [JsonPropertyName("RoomCurrencyConfig")]
    public RoomCurrencyConfig RoomCurrencyConfig { get; set; } = new();

    // GetObjectKey<ServerMaintenanceDTO>. Required key. The deserializer
    // accepts null without throwing, but the C# property getter on the
    // client doesn't null-check before use during boot. Send a real DTO
    // with StartsInMinutes far in the future = "no upcoming maintenance".
    [JsonPropertyName("ServerMaintenance")]
    public ServerMaintenanceDTO? ServerMaintenance { get; set; } = new();

    // GetObjectKey<AutoMicMutingConfig>. Required by the client AND
    // dereferenced by AudioManager.Initialize during PostLogin boot —
    // null causes:
    //   NullReferenceException at RecNet.Config.get_AutoMicMutingConfig
    //   at AudioManager.Initialize
    // which kills the boot sequence with "Error initializing Core Systems".
    // Must be a real object with all 8 float fields populated.
    [JsonPropertyName("AutoMicMutingConfig")]
    public AutoMicMutingConfig AutoMicMutingConfig { get; set; } = new();

    [JsonPropertyName("PhotonConfig")]
    public PhotonConfig PhotonConfig { get; set; } = new();

    [JsonPropertyName("MatchmakingParams")]
    public MatchmakingParams MatchmakingParams { get; set; } = new();

    [JsonPropertyName("LevelProgressionMaps")]
    public List<LevelProgressionEntry> LevelProgressionMaps { get; set; } = LevelProgressionEntry.Default();

    [JsonPropertyName("DailyObjectives")]
    public List<List<DailyObjective>> DailyObjectives { get; set; } = DailyObjective.DefaultSets();

    [JsonPropertyName("ConfigTable")]
    public Dictionary<string, string> ConfigTable { get; set; } = [];

    [JsonPropertyName("ServiceUrls")]
    public Dictionary<string, string> ServiceUrls { get; set; } = [];
}

/// <summary>What the client would take without it, too.</summary>
public class StorefrontConfig
{
    [JsonPropertyName("MinPlayerLevelForGifting")]
    public int MinPlayerLevelForGifting { get; set; } = 15;
}

/// <summary>Has to be there: without it the "Add Key" button of the room
/// settings throws (<c>RoomKeyListModel.CheckIfCanCreateLink</c>).</summary>
public class RoomKeyConfig
{
    public const int MaxKeys = 100;

    [JsonPropertyName("MaxKeysPerRoom")]
    public int MaxKeysPerRoom { get; set; } = MaxKeys;
}

/// <summary>How long the client collects awarded room currency before it sends
/// it. What it would take without it, too.</summary>
public class RoomCurrencyConfig
{
    [JsonPropertyName("AwardCurrencyCooldownSeconds")]
    public float AwardCurrencyCooldownSeconds { get; set; } = 60;
}

public class PhotonConfig
{
    [JsonPropertyName("AppId")]
    public string AppId { get; set; } = string.Empty;

    [JsonPropertyName("VoiceAppId")]
    public string VoiceAppId { get; set; } = string.Empty;

    [JsonPropertyName("CloudRegion")]
    public string CloudRegion { get; set; } = "us";

    [JsonPropertyName("CrcCheckEnabled")]
    public bool CrcCheckEnabled { get; set; } = false;

    [JsonPropertyName("EnableServerTracingAfterDisconnect")]
    public bool EnableServerTracingAfterDisconnect { get; set; } = false;
}

public class MatchmakingParams
{
    [JsonPropertyName("MaxPlayersPerRoom")]
    public int MaxPlayersPerRoom { get; set; } = 8;

    [JsonPropertyName("MinPlayersToStart")]
    public int MinPlayersToStart { get; set; } = 1;
}

public class LevelProgressionEntry
{
    [JsonPropertyName("Level")]
    public int Level { get; set; }

    // Note the lowercase 'p' — the client's RecRoomConfig.Deserialize calls
    // Util.GetKey<int>("RequiredXp", ...). PascalCase XP would miss.
    [JsonPropertyName("RequiredXp")]
    public int RequiredXp { get; set; }

    public const int MaxLevel = 100;

    /// <summary>All the XP it takes to get to a level: 0, 100, 400, 900 …</summary>
    public static int TotalXpFor(int level) => 100 * (Math.Max(level, 1) - 1) * (Math.Max(level, 1) - 1);

    /// <summary><see cref="RequiredXp"/> is what the step from the level before
    /// takes: the client's level bar is a player's XP since the last level
    /// divided by the entry of the next one, and full without such an entry
    /// (<c>DGFGIFIHCAJ.JIHCBHFJCIF</c>).</summary>
    public static List<LevelProgressionEntry> Default() =>
        Enumerable.Range(2, MaxLevel - 1)
            .Select(level => new LevelProgressionEntry { Level = level, RequiredXp = TotalXpFor(level) - TotalXpFor(level - 1) })
            .ToList();
}

// Inner item shape for RecRoomConfig.DailyObjectives, verified by the
// disassembled iteration body — only "type" and "score" are read. Other
// fields the client doesn't read get ignored, so we only send these two.
public class DailyObjective
{
    [JsonPropertyName("type")]
    public int Type { get; set; }

    [JsonPropertyName("score")]
    public int Score { get; set; }

    /// <summary>One set per day of the week, Sunday first: the client takes
    /// the one of its own <c>DateTime.Today.DayOfWeek</c>. The types are the
    /// client's ObjectiveType numbers, only ones it counts itself
    /// (<c>PlayerObjectiveTracker</c>) and shows a proper sentence for; every
    /// day has something that can be done alone.</summary>
    public static List<List<DailyObjective>> DefaultSets() =>
    [
        [Of(PlayAnyGame, 3), Of(EliminateQuestEnemies, 20), Of(ScoreRecCenterBasket, 3)],
        [Of(PlayDodgeball, 2), Of(DiscGolfHolesUnderPar, 3), Of(CheerSomeone, 1)],
        [Of(PlaySoccer, 2), Of(PlayBowling, 1), Of(GoToRecCenter, 1)],
        [Of(PlayPaintball, 2), Of(BowlingStrikes, 3), Of(ScoreRecCenterBasket, 3)],
        [Of(PlayLaserTag, 2), Of(PaddleballScores, 5), Of(GoToRecCenter, 1)],
        [Of(PlayAQuest, 1), Of(PlayRecRoyale, 1), Of(CheerSomeone, 1)],
        [Of(PlayStuntRunner, 1), Of(HitPaintballOpponents, 10), Of(PlayAnyGame, 3)],
    ];

    private const int CheerSomeone = 6, GoToRecCenter = 30, PlayAnyGame = 31,
        ScoreRecCenterBasket = 35, DiscGolfHolesUnderPar = 202, PlayDodgeball = 301, PaddleballScores = 402,
        PlayPaintball = 500, HitPaintballOpponents = 502, PlaySoccer = 801, PlayBowling = 900, BowlingStrikes = 902,
        PlayAQuest = 1000, EliminateQuestEnemies = 1003, PlayLaserTag = 2000, PlayRecRoyale = 3000, PlayStuntRunner = 4000;

    /// <param name="times">How often: the client reads it from
    /// <see cref="Score"/>.</param>
    private static DailyObjective Of(int type, int times) => new() { Type = type, Score = times };
}

/// <summary>
/// RecNet.AutoMicMutingConfig — dump.cs class, Deserialize at RVA 0xFA3AE0.
/// All 8 float fields are required (Util.GetKey&lt;float&gt;). Defaults are
/// "feature effectively disabled" — high thresholds, no force-mute.
/// </summary>
public class AutoMicMutingConfig
{
    [JsonPropertyName("MicSpamVolumeThreshold")]
    public float MicSpamVolumeThreshold { get; set; } = 1.0f;

    [JsonPropertyName("MicVolumeSampleInterval")]
    public float MicVolumeSampleInterval { get; set; } = 0.1f;

    [JsonPropertyName("MicVolumeSampleRollingWindowLength")]
    public float MicVolumeSampleRollingWindowLength { get; set; } = 5.0f;

    [JsonPropertyName("MicSpamSamplePercentageForWarning")]
    public float MicSpamSamplePercentageForWarning { get; set; } = 1.0f;

    [JsonPropertyName("MicSpamSamplePercentageForWarningToEnd")]
    public float MicSpamSamplePercentageForWarningToEnd { get; set; } = 0.5f;

    [JsonPropertyName("MicSpamSamplePercentageForForceMute")]
    public float MicSpamSamplePercentageForForceMute { get; set; } = 1.0f;

    [JsonPropertyName("MicSpamSamplePercentageForForceMuteToEnd")]
    public float MicSpamSamplePercentageForForceMuteToEnd { get; set; } = 0.5f;

    [JsonPropertyName("MicSpamWarningStateVolumeMultiplier")]
    public float MicSpamWarningStateVolumeMultiplier { get; set; } = 1.0f;
}

/// <summary>
/// RecNet.ServerMaintenanceDTO — dump.cs, Deserialize at RVA 0xAF5450.
/// Single required key: StartsInMinutes (int). A large positive value
/// means "maintenance window is far away" = effectively never.
/// </summary>
public class ServerMaintenanceDTO
{
    [JsonPropertyName("StartsInMinutes")]
    public int StartsInMinutes { get; set; } = int.MaxValue;
}

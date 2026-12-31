namespace DorkNet.Server.Services;

/// <summary>
/// Base scenes (<c>UnitySceneId</c>) added to the game after the 2023.03.21
/// client. That client refuses the room with "RecNet room scene contains
/// unknown scene location ID". They are all blank rooms to build in, so an
/// imported sub-room stands in the Maker Room instead.
/// </summary>
public static class BaseScenes
{
    public const string MakerRoom = "a75f7547-79eb-47c6-8986-6767abcb4f92";

    private static readonly HashSet<string> Later = new(StringComparer.OrdinalIgnoreCase)
    {
        "5d4e40d8-f289-4295-a6e1-4f907835007d", // "Rooms 2", where newer rooms are made
        "2a5bd0b7-9f3a-4c5b-8d7d-37f75a33ce53",
        "6653a649-bb18-42dc-9742-c66a9399f1a5",
        "1c92f780-baf1-4bd8-aa15-27cca0aa7396",
        "41dcd3f4-4435-4eff-8b4d-c7603ef17c59",
    };

    /// <summary>The scene this client can open for <paramref name="unitySceneId"/>;
    /// null stays null.</summary>
    public static string? ForClient(string? unitySceneId)
        => unitySceneId is not null && Later.Contains(unitySceneId) ? MakerRoom : unitySceneId;
}

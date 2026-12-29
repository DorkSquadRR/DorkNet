namespace DorkNet.Server.Services;

/// <summary>Text from a request, made safe to log. The plain console output
/// prints strings as they are, so a line break in one could pass for a log
/// line of its own.</summary>
public static class LogText
{
    public static string OneLine(string? value) =>
        (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
}

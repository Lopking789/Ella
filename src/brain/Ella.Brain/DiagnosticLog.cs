using System.Text.Json;

namespace Ella.Brain;

internal static class DiagnosticLog
{
    private static readonly bool Enabled =
        Environment.GetEnvironmentVariable("ELLA_DIAGNOSTICS") is "1" or "true" or "on";

    public static void Write(string boundary, string message, object? data = null)
    {
        if (!Enabled)
        {
            return;
        }

        var suffix = data is null
            ? string.Empty
            : $" | {JsonSerializer.Serialize(data, Protocol.JsonOptions)}";
        Console.Error.WriteLine(
            $"[{DateTimeOffset.UtcNow:O}] [ELLA-DIAG] [{boundary}] {message}{suffix}");
    }
}

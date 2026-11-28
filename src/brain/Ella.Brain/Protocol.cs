using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ella.Brain;

internal static class Protocol
{
    public const int Version = 1;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Event(
        string type,
        string? messageId = null,
        string? conversationId = null,
        object? payload = null)
    {
        return JsonSerializer.Serialize(new Envelope(
            Version,
            type,
            messageId,
            conversationId,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            payload), JsonOptions);
    }
}

internal sealed record Envelope(
    int Version,
    string Type,
    string? MessageId,
    string? ConversationId,
    long TimestampMs,
    object? Payload);

internal sealed record BrainRequest(
    string Text,
    string Mode,
    string ConversationId,
    string MessageId,
    EllaPromptLayers? PromptLayers = null,
    IReadOnlyList<ConversationTurn>? History = null);

internal sealed record ConversationTurn(string Role, string Content);

using System.Text.Json;

namespace Ella.Brain;

internal sealed record VoiceProfile(
    string Engine,
    string? VoiceId,
    double Expressiveness,
    double Speed,
    double EmotionalIntensity);

internal sealed record ReviewProfile(bool ImportantTasks, int MaxRevisionCycles);

internal sealed record PersonalityProfile(
    string Id,
    string Name,
    string SystemPrompt,
    string PreferredBrain,
    string ResponseStyle,
    VoiceProfile Voice,
    IReadOnlyList<string> ToolPermissions,
    string MemoryBehavior,
    ReviewProfile ReviewRequirements);

internal sealed class PersonalityProfileStore
{
    private readonly Dictionary<string, PersonalityProfile> _profiles;

    private PersonalityProfileStore(Dictionary<string, PersonalityProfile> profiles)
    {
        _profiles = profiles;
    }

    public static PersonalityProfileStore Load(string? configuredDirectory = null)
    {
        var directory = configuredDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Environment.GetEnvironmentVariable("ELLA_PROFILES_DIR");
        }
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(Environment.CurrentDirectory, "profiles");
        }
        if (!Directory.Exists(directory) && Directory.Exists("/usr/share/ella/profiles"))
        {
            directory = "/usr/share/ella/profiles";
        }
        if (!Directory.Exists(directory) && Directory.Exists("/usr/local/share/ella/profiles"))
        {
            directory = "/usr/local/share/ella/profiles";
        }

        var profiles = new Dictionary<string, PersonalityProfile>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                var profile = Parse(id, File.ReadAllText(path));
                profiles.Add(id, profile);
            }
        }

        if (!profiles.ContainsKey("default"))
        {
            profiles.Add("default", BuiltInDefault());
        }
        return new PersonalityProfileStore(profiles);
    }

    public PersonalityProfile Resolve(string? id) =>
        !string.IsNullOrWhiteSpace(id) && _profiles.TryGetValue(id, out var profile)
            ? profile
            : _profiles["default"];

    public object Describe() => _profiles.Values
        .OrderBy(profile => profile.Id, StringComparer.Ordinal)
        .Select(profile => new
        {
            id = profile.Id,
            name = profile.Name,
            preferredBrain = profile.PreferredBrain,
            memoryBehavior = profile.MemoryBehavior,
            voiceEngine = profile.Voice.Engine
        });

    internal static PersonalityProfile Parse(string id, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1)
        {
            throw new InvalidDataException($"Unsupported profile schema in {id}.");
        }

        var voice = root.GetProperty("voice");
        var review = root.GetProperty("reviewRequirements");
        var permissions = root.GetProperty("toolPermissions").EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .Where(item => item.Length > 0)
            .ToArray();
        return new PersonalityProfile(
            id,
            Required(root, "name"),
            Required(root, "systemPrompt"),
            Required(root, "preferredBrain"),
            Required(root, "responseStyle"),
            new VoiceProfile(
                Required(voice, "engine"),
                voice.TryGetProperty("voiceId", out var voiceId) && voiceId.ValueKind == JsonValueKind.String
                    ? voiceId.GetString()
                    : null,
                voice.GetProperty("expressiveness").GetDouble(),
                voice.GetProperty("speed").GetDouble(),
                voice.GetProperty("emotionalIntensity").GetDouble()),
            permissions,
            Required(root, "memoryBehavior"),
            new ReviewProfile(
                review.GetProperty("importantTasks").GetBoolean(),
                review.GetProperty("maxRevisionCycles").GetInt32()));
    }

    private static string Required(JsonElement element, string name)
    {
        var value = element.GetProperty(name).GetString();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"Profile field '{name}' cannot be empty.")
            : value;
    }

    private static PersonalityProfile BuiltInDefault() => new(
        "default",
        "Ella",
        "You are Ella, a thoughtful native desktop AI assistant.",
        "SOL",
        "clear, warm, concise",
        new VoiceProfile("chatterbox", null, 0.7, 1.0, 0.5),
        [],
        "ask_before_persisting",
        new ReviewProfile(true, 3));
}

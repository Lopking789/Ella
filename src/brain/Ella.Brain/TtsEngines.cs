using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace Ella.Brain;

internal interface ITtsEngine
{
    string Id { get; }
    string DisplayName { get; }
    Task SynthesizeAsync(
        string text,
        string outputPath,
        VoiceProfile profile,
        CancellationToken cancellationToken);
}

[SupportedOSPlatform("linux")]
internal abstract class ExternalTtsEngine(
    string id,
    string displayName,
    string executable,
    string? authorizedVoicePath) : ITtsEngine
{
    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;

    public async Task SynthesizeAsync(
        string text,
        string outputPath,
        VoiceProfile profile,
        CancellationToken cancellationToken)
    {
        var textPath = outputPath + ".txt";
        await File.WriteAllTextAsync(textPath, text, cancellationToken);
        try
        {
            var startInfo = BuildStartInfo(textPath, outputPath, profile);
            using var process = Process.Start(startInfo)
                ?? throw new BackendUnavailableException(
                    "tts_start_failed", $"Could not start {DisplayName}.");
            var outputDrain = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorDrain = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
                throw;
            }
            _ = await outputDrain;
            _ = await errorDrain;
            if (process.ExitCode != 0 || !File.Exists(outputPath) || new FileInfo(outputPath).Length <= 44)
            {
                throw new BackendUnavailableException(
                    "tts_synthesis_failed", $"{DisplayName} did not produce a playable WAV file.");
            }
        }
        finally
        {
            File.Delete(textPath);
        }
    }

    internal ProcessStartInfo BuildStartInfo(
        string textPath,
        string outputPath,
        VoiceProfile profile)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        Add(startInfo, "--text-file", textPath);
        Add(startInfo, "--output", outputPath);
        Add(startInfo, "--speed", profile.Speed.ToString(CultureInfo.InvariantCulture));
        Add(startInfo, "--expressiveness", profile.Expressiveness.ToString(CultureInfo.InvariantCulture));
        Add(startInfo, "--emotional-intensity",
            profile.EmotionalIntensity.ToString(CultureInfo.InvariantCulture));
        if (authorizedVoicePath is not null)
        {
            Add(startInfo, "--voice", authorizedVoicePath);
        }
        return startInfo;
    }

    private static void Add(ProcessStartInfo startInfo, string name, string value)
    {
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }
}

[SupportedOSPlatform("linux")]
internal sealed class ChatterboxEngine(string executable, string? authorizedVoicePath)
    : ExternalTtsEngine(
        "chatterbox",
        "Chatterbox expressive voice",
        executable,
        authorizedVoicePath);

[SupportedOSPlatform("linux")]
internal sealed class KokoroEngine(string executable, string? authorizedVoicePath)
    : ExternalTtsEngine(
        "kokoro",
        "Kokoro lightweight voice",
        executable,
        authorizedVoicePath);

[SupportedOSPlatform("linux")]
internal sealed class TtsCoordinator : IAsyncDisposable
{
    private readonly Dictionary<string, ITtsEngine> _engines;
    private readonly string _playbackExecutable;
    private readonly string _runtimeDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _activeCancellation;
    private Process? _playbackProcess;

    private TtsCoordinator(
        IEnumerable<ITtsEngine> engines,
        string playbackExecutable,
        string runtimeDirectory)
    {
        _engines = engines.ToDictionary(engine => engine.Id, StringComparer.OrdinalIgnoreCase);
        _playbackExecutable = playbackExecutable;
        _runtimeDirectory = runtimeDirectory;
        Directory.CreateDirectory(_runtimeDirectory);
        File.SetUnixFileMode(_runtimeDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public IReadOnlyCollection<string> EngineIds => _engines.Keys;

    public static TtsCoordinator? TryCreateFromEnvironment(string socketPath)
    {
        if (!IsEnabled(Environment.GetEnvironmentVariable("ELLA_TTS_ENABLED")))
        {
            return null;
        }

        var voicePath = Environment.GetEnvironmentVariable("ELLA_TTS_VOICE");
        if (!string.IsNullOrWhiteSpace(voicePath))
        {
            if (!File.Exists(voicePath) ||
                !IsEnabled(Environment.GetEnvironmentVariable("ELLA_TTS_VOICE_AUTHORIZED")))
            {
                throw new BackendUnavailableException(
                    "tts_voice_not_authorized",
                    "A custom voice may only be used after confirming that you have permission to use it.");
            }
            voicePath = Path.GetFullPath(voicePath);
        }

        var engines = new List<ITtsEngine>();
        var chatterbox = FindExecutable(Environment.GetEnvironmentVariable("ELLA_CHATTERBOX_RUNNER"));
        if (chatterbox is not null)
        {
            engines.Add(new ChatterboxEngine(chatterbox, voicePath));
        }
        var kokoro = FindExecutable(Environment.GetEnvironmentVariable("ELLA_KOKORO_RUNNER"));
        if (kokoro is not null)
        {
            engines.Add(new KokoroEngine(kokoro, voicePath));
        }
        var playback = FindExecutable(
            Environment.GetEnvironmentVariable("ELLA_AUDIO_PLAYBACK_PATH"),
            Path.Combine(Environment.CurrentDirectory, "build/src/native/audio/ella-audio-playback"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "ella-audio-playback")),
            "/usr/lib/ella/ella-audio-playback");
        if (engines.Count == 0 || playback is null)
        {
            return null;
        }

        var socketDirectory = Path.GetDirectoryName(Path.GetFullPath(socketPath))!;
        return new TtsCoordinator(engines, playback, Path.Combine(socketDirectory, "tts"));
    }

    public async Task<string> SpeakAsync(
        string text,
        VoiceProfile profile,
        CancellationToken cancellationToken)
    {
        await StopAsync();
        await _gate.WaitAsync(cancellationToken);
        var outputPath = Path.Combine(_runtimeDirectory, $"speech-{Guid.NewGuid():N}.wav");
        try
        {
            var engine = ResolveEngine(profile.Engine);
            _activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await engine.SynthesizeAsync(text, outputPath, profile, _activeCancellation.Token);

            var startInfo = new ProcessStartInfo
            {
                FileName = _playbackExecutable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--input");
            startInfo.ArgumentList.Add(outputPath);
            _playbackProcess = Process.Start(startInfo)
                ?? throw new BackendUnavailableException(
                    "tts_playback_start_failed", "Could not start Ella's PipeWire playback process.");
            var outputDrain = _playbackProcess.StandardOutput.ReadToEndAsync(_activeCancellation.Token);
            var errorDrain = _playbackProcess.StandardError.ReadToEndAsync(_activeCancellation.Token);
            try
            {
                await _playbackProcess.WaitForExitAsync(_activeCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                if (!_playbackProcess.HasExited)
                {
                    _playbackProcess.Kill(entireProcessTree: true);
                    await _playbackProcess.WaitForExitAsync(CancellationToken.None);
                }
                throw;
            }
            _ = await outputDrain;
            _ = await errorDrain;
            if (_playbackProcess.ExitCode != 0)
            {
                throw new BackendUnavailableException(
                    "tts_playback_failed", "PipeWire could not play Ella's synthesized voice.");
            }
            return engine.Id;
        }
        finally
        {
            _playbackProcess?.Dispose();
            _playbackProcess = null;
            _activeCancellation?.Dispose();
            _activeCancellation = null;
            File.Delete(outputPath);
            _gate.Release();
        }
    }

    public Task StopAsync()
    {
        _activeCancellation?.Cancel();
        if (_playbackProcess is { HasExited: false })
        {
            _playbackProcess.Kill(entireProcessTree: true);
        }
        return Task.CompletedTask;
    }

    private ITtsEngine ResolveEngine(string requested)
    {
        if (_engines.TryGetValue(requested, out var exact))
        {
            return exact;
        }
        if (_engines.TryGetValue("chatterbox", out var primary))
        {
            return primary;
        }
        if (_engines.TryGetValue("kokoro", out var fallback))
        {
            return fallback;
        }
        throw new BackendUnavailableException("tts_unavailable", "No Ella TTS engine is configured.");
    }

    private static bool IsEnabled(string? value) =>
        value is not null && (value.Equals("1", StringComparison.Ordinal) ||
                              value.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static string? FindExecutable(params string?[] candidates)
    {
        foreach (var candidate in candidates.Where(candidate => !string.IsNullOrWhiteSpace(candidate)))
        {
            if (Path.IsPathRooted(candidate!) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var match = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => Path.Combine(directory, candidate!))
                .FirstOrDefault(File.Exists);
            if (match is not null)
            {
                return match;
            }
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await _gate.WaitAsync();
        _gate.Release();
        _gate.Dispose();
    }
}

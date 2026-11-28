using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Ella.Brain;

[SupportedOSPlatform("linux")]
internal sealed class VoiceCoordinator : IAsyncDisposable
{
    private readonly string _captureExecutable;
    private readonly string _whisperExecutable;
    private readonly string _whisperModel;
    private readonly string? _vadModel;
    private readonly string _runtimeDirectory;
    private Process? _captureProcess;
    private string? _capturePath;

    private VoiceCoordinator(
        string captureExecutable,
        string whisperExecutable,
        string whisperModel,
        string? vadModel,
        string runtimeDirectory)
    {
        _captureExecutable = captureExecutable;
        _whisperExecutable = whisperExecutable;
        _whisperModel = whisperModel;
        _vadModel = vadModel;
        _runtimeDirectory = runtimeDirectory;
        Directory.CreateDirectory(_runtimeDirectory);
        File.SetUnixFileMode(_runtimeDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public bool IsCapturing => _captureProcess is { HasExited: false };
    public bool HasCaptureSession => _captureProcess is not null;

    public static VoiceCoordinator? TryCreateFromEnvironment(string socketPath)
    {
        var capture = FindExecutable(
            Environment.GetEnvironmentVariable("ELLA_AUDIO_CAPTURE_PATH"),
            [Path.Combine(Environment.CurrentDirectory, "build/src/native/audio/ella-audio-capture"),
             Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "ella-audio-capture")),
             "/usr/lib/ella/ella-audio-capture"]);
        var whisper = FindExecutable(
            Environment.GetEnvironmentVariable("ELLA_WHISPER_CLI"), ["whisper-cli"]);
        var model = Environment.GetEnvironmentVariable("ELLA_WHISPER_MODEL");
        if (capture is null || whisper is null || string.IsNullOrWhiteSpace(model) || !File.Exists(model))
        {
            return null;
        }

        var vad = Environment.GetEnvironmentVariable("ELLA_WHISPER_VAD_MODEL");
        if (!string.IsNullOrWhiteSpace(vad) && !File.Exists(vad))
        {
            vad = null;
        }
        var socketDirectory = Path.GetDirectoryName(Path.GetFullPath(socketPath))!;
        return new VoiceCoordinator(
            capture, whisper, Path.GetFullPath(model), vad, Path.Combine(socketDirectory, "voice"));
    }

    public Task StartCaptureAsync(bool continuous, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsCapturing)
        {
            throw new BackendUnavailableException(
                "voice_already_capturing", "Ella is already listening.");
        }

        _capturePath = Path.Combine(_runtimeDirectory, $"capture-{Guid.NewGuid():N}.wav");
        var startInfo = new ProcessStartInfo
        {
            FileName = _captureExecutable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(_capturePath);
        if (continuous)
        {
            startInfo.ArgumentList.Add("--vad");
            startInfo.ArgumentList.Add("--duration-ms");
            startInfo.ArgumentList.Add("30000");
        }
        _captureProcess = Process.Start(startInfo)
            ?? throw new BackendUnavailableException(
                "audio_capture_start_failed", "Could not start Ella's PipeWire capture process.");
        _captureProcess.OutputDataReceived += static (_, _) => { };
        _captureProcess.ErrorDataReceived += static (_, _) => { };
        _captureProcess.BeginOutputReadLine();
        _captureProcess.BeginErrorReadLine();
        return Task.CompletedTask;
    }

    public Task WaitForCaptureExitAsync(CancellationToken cancellationToken)
    {
        var process = _captureProcess ?? throw new BackendUnavailableException(
            "voice_not_capturing", "Ella is not currently listening.");
        return process.WaitForExitAsync(cancellationToken);
    }

    public async Task<string> StopAndTranscribeAsync(CancellationToken cancellationToken)
    {
        if (_captureProcess is null || _capturePath is null)
        {
            throw new BackendUnavailableException(
                "voice_not_capturing", "Ella is not currently listening.");
        }

        var capturePath = _capturePath;
        try
        {
            if (!_captureProcess.HasExited && Kill(_captureProcess.Id, SignalInterrupt) != 0)
            {
                _captureProcess.Kill(entireProcessTree: true);
            }
            using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await _captureProcess.WaitForExitAsync(stopTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _captureProcess.Kill(entireProcessTree: true);
                await _captureProcess.WaitForExitAsync(cancellationToken);
            }

            if (!File.Exists(capturePath) || new FileInfo(capturePath).Length <= 44)
            {
                throw new BackendUnavailableException(
                    "empty_voice_capture", "No microphone audio was captured.");
            }
            return await TranscribeAsync(capturePath, cancellationToken);
        }
        finally
        {
            _captureProcess.Dispose();
            _captureProcess = null;
            _capturePath = null;
            File.Delete(capturePath);
        }
    }

    private async Task<string> TranscribeAsync(string audioPath, CancellationToken cancellationToken)
    {
        var outputBase = Path.Combine(_runtimeDirectory, $"transcript-{Guid.NewGuid():N}");
        var outputJson = outputBase + ".json";
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _whisperExecutable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[]
                     {
                         "--model", _whisperModel, "--file", audioPath, "--output-json",
                         "--output-file", outputBase, "--no-prints", "--language", "auto"
                     })
            {
                startInfo.ArgumentList.Add(argument);
            }
            if (_vadModel is not null)
            {
                startInfo.ArgumentList.Add("--vad");
                startInfo.ArgumentList.Add("--vad-model");
                startInfo.ArgumentList.Add(_vadModel);
            }

            using var process = Process.Start(startInfo)
                ?? throw new BackendUnavailableException(
                    "whisper_start_failed", "Could not start whisper.cpp.");
            var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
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
            _ = await standardOutput;
            _ = await standardError;
            if (process.ExitCode != 0 || !File.Exists(outputJson))
            {
                throw new BackendUnavailableException(
                    "whisper_failed", "whisper.cpp could not transcribe the recording.");
            }

            var json = await File.ReadAllTextAsync(outputJson, cancellationToken);
            var transcript = ParseTranscript(json);
            if (string.IsNullOrWhiteSpace(transcript))
            {
                throw new BackendUnavailableException(
                    "empty_transcription", "No speech was recognized.");
            }
            return transcript;
        }
        finally
        {
            File.Delete(outputJson);
        }
    }

    internal static string ParseTranscript(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("transcription", out var transcription) ||
            transcription.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }
        var result = new StringBuilder();
        foreach (var segment in transcription.EnumerateArray())
        {
            if (segment.TryGetProperty("text", out var text))
            {
                result.Append(text.GetString());
            }
        }
        return result.ToString().Trim();
    }

    private static string? FindExecutable(string? configured, IEnumerable<string> candidates)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }
        foreach (var candidate in candidates)
        {
            if (Path.IsPathRooted(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var match = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => Path.Combine(directory, candidate))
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
        if (IsCapturing && _captureProcess is not null)
        {
            _captureProcess.Kill(entireProcessTree: true);
            await _captureProcess.WaitForExitAsync();
        }
        _captureProcess?.Dispose();
        if (_capturePath is not null)
        {
            File.Delete(_capturePath);
        }
    }

    private const int SignalInterrupt = 2;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int processId, int signal);
}

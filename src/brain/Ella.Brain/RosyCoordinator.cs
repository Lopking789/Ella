using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ella.Brain;

internal sealed record RosyRequest(
    string Source,
    int ClipCount,
    int ClipSeconds,
    bool Captions,
    bool SemanticRanking,
    RosyEditingOptions? EditingOptions = null);

internal sealed record RosySemanticCandidate(
    int Id,
    double StartSeconds,
    int AudioScore,
    string Transcript);

internal sealed record RosyClip(
    int Index,
    double StartSeconds,
    double DurationSeconds,
    int Score,
    string SelectionReason,
    bool Captions,
    string Path,
    string ThumbnailPath,
    string PreviewPath,
    RosyEditDebug Debug);

internal sealed record RosyMoment(double StartSeconds, int Score, string Reason);
internal sealed record RosySourcePreview(
    string Title, string Channel, double DurationSeconds, string ThumbnailUrl, string WebpageUrl);
internal sealed record RosyDownloadProgress(
    long DownloadedBytes, long TotalBytes, double BytesPerSecond, int EtaSeconds);

internal sealed record RosyResult(
    string JobId,
    string OutputDirectory,
    double SourceDurationSeconds,
    bool CaptionsEnabled,
    bool SemanticRanked,
    IReadOnlyList<RosyClip> Clips);

internal sealed class RosyCoordinator
{
    private readonly string _ffmpegPath;
    private readonly string _ffprobePath;
    private readonly string _outputRoot;
    private readonly string? _whisperPath;
    private readonly string? _whisperModel;
    private readonly string? _ytDlpPath;
    private readonly string? _nodePath;

    private RosyCoordinator(
        string ffmpegPath,
        string ffprobePath,
        string outputRoot,
        string? whisperPath,
        string? whisperModel,
        string? ytDlpPath,
        string? nodePath)
    {
        _ffmpegPath = ffmpegPath;
        _ffprobePath = ffprobePath;
        _outputRoot = outputRoot;
        _whisperPath = whisperPath;
        _whisperModel = whisperModel;
        _ytDlpPath = ytDlpPath;
        _nodePath = nodePath;
    }

    public static RosyCoordinator? TryCreate()
    {
        var ffmpeg = FindExecutable("ffmpeg");
        var ffprobe = FindExecutable("ffprobe");
        if (ffmpeg is null || ffprobe is null)
        {
            return null;
        }

        var configuredRoot = Environment.GetEnvironmentVariable("ELLA_ROSY_OUTPUT_DIR");
        var videosRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrWhiteSpace(videosRoot))
        {
            videosRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
        }
        var root = string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.Combine(videosRoot, "Rosy")
            : Path.GetFullPath(configuredRoot);
        var whisper = FindConfiguredExecutable(
            Environment.GetEnvironmentVariable("ELLA_WHISPER_CLI"), "whisper-cli");
        var whisperModel = Environment.GetEnvironmentVariable("ELLA_WHISPER_MODEL");
        if (string.IsNullOrWhiteSpace(whisperModel) || !File.Exists(whisperModel) ||
            !IsPlausibleWhisperModel(whisperModel))
        {
            whisper = null;
            whisperModel = null;
        }
        var ytDlp = FindConfiguredExecutable(
            Environment.GetEnvironmentVariable("ELLA_YTDLP_PATH"), "yt-dlp");
        return new RosyCoordinator(
            ffmpeg, ffprobe, root, whisper, whisperModel, ytDlp, FindExecutable("node"));
    }

    public string OutputRoot => _outputRoot;
    public bool CaptionsAvailable =>
        (_whisperPath is not null && _whisperModel is not null) || _ytDlpPath is not null;
    public bool YouTubeAvailable => _ytDlpPath is not null;
    public bool WhisperAvailable => _whisperPath is not null && _whisperModel is not null;
    public string WhisperModelName => _whisperModel is null
        ? string.Empty
        : Path.GetFileNameWithoutExtension(_whisperModel);

    internal static bool IsPlausibleWhisperModel(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        var name = Path.GetFileName(path).ToLowerInvariant();
        var length = new FileInfo(path).Length;
        // Catch interrupted downloads of the model Rosy recommends. Smaller Whisper models
        // remain valid, so the guard is intentionally tied to known large-model filenames.
        if (name.Contains("large-v3-turbo-q5_0", StringComparison.Ordinal))
        {
            return length >= 500L * 1024 * 1024;
        }
        if (name.Contains("large-v3-turbo", StringComparison.Ordinal))
        {
            return length >= 1400L * 1024 * 1024;
        }
        return length >= 25L * 1024 * 1024;
    }

    public async Task<RosySourcePreview> PreviewSourceAsync(
        string source, CancellationToken cancellationToken)
    {
        source = ValidateSource(source);
        if (!IsYouTubeUrl(source))
        {
            throw new BackendUnavailableException(
                "rosy_preview_not_supported", "Rosy previews YouTube links before importing them.");
        }
        if (_ytDlpPath is null)
        {
            throw new BackendUnavailableException(
                "rosy_youtube_import_unavailable", "Rosy needs yt-dlp to preview YouTube links.");
        }
        var startInfo = new ProcessStartInfo(_ytDlpPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "--no-playlist", "--skip-download", "--dump-single-json" })
        {
            startInfo.ArgumentList.Add(argument);
        }
        if (_nodePath is not null)
        {
            startInfo.ArgumentList.Add("--js-runtimes");
            startInfo.ArgumentList.Add($"node:{_nodePath}");
        }
        startInfo.ArgumentList.Add(source);
        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new BackendUnavailableException(
                "rosy_preview_failed", TrimDiagnostic(result.StandardError));
        }
        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        return new RosySourcePreview(
            root.TryGetProperty("title", out var title) ? title.GetString() ?? "YouTube video" : "YouTube video",
            root.TryGetProperty("channel", out var channel) ? channel.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("duration", out var duration) && duration.TryGetDouble(out var seconds)
                ? seconds : 0,
            root.TryGetProperty("thumbnail", out var thumbnail) ? thumbnail.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("webpage_url", out var webpage) ? webpage.GetString() ?? source : source);
    }

    public async Task<RosyResult> CreateClipsAsync(
        RosyRequest request,
        Func<int, int, string, Task> reportProgress,
        Func<IReadOnlyList<RosySemanticCandidate>, CancellationToken,
            Task<IReadOnlyList<int>>>? semanticRanker,
        CancellationToken cancellationToken)
    {
        var source = ValidateSource(request.Source);
        var editingOptions = request.EditingOptions ?? RosyEditingOptions.TikTok;
        if (request.ClipCount is < 1 or > 10)
        {
            throw new BackendUnavailableException(
                "rosy_invalid_clip_count", "Rosy can create between 1 and 10 clips per job.");
        }
        if (request.ClipSeconds is < 10 or > 90)
        {
            throw new BackendUnavailableException(
                "rosy_invalid_clip_length", "Rosy clips must be between 10 and 90 seconds.");
        }

        var jobId = $"rosy-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..37];
        var outputDirectory = Path.Combine(_outputRoot, jobId);
        Directory.CreateDirectory(outputDirectory);

        await using var resolvedSource = await ResolveSourceAsync(
            source, outputDirectory, reportProgress, cancellationToken);
        source = resolvedSource.Path;
        var sourceSubtitle = resolvedSource.SubtitlePath;
        var sourceTitle = resolvedSource.Title;

        await reportProgress(0, request.ClipCount, "Inspecting the source video");
        var duration = await ProbeDurationAsync(source, cancellationToken);
        if (duration <= 0.0)
        {
            throw new BackendUnavailableException(
                "rosy_invalid_source", "Rosy could not determine the source video duration.");
        }
        var sourceGeometry = await ProbeVideoGeometryAsync(source, cancellationToken);
        var sourceHasAudio = await ProbeHasAudioAsync(source, cancellationToken);

        var effectiveDuration = Math.Min(request.ClipSeconds, Math.Max(1.0, duration));
        await reportProgress(0, request.ClipCount, "Listening for high-energy moments");
        IReadOnlyList<RosyMoment> moments;
        try
        {
            var audioEnvelope = await ExtractAudioEnvelopeAsync(source, cancellationToken);
            var poolSize = request.SemanticRanking && CaptionsAvailable
                ? Math.Min(10, Math.Max(request.ClipCount, request.ClipCount * 2))
                : request.ClipCount;
            moments = BuildSmartMoments(duration, effectiveDuration, poolSize, audioEnvelope);
        }
        catch (BackendUnavailableException)
        {
            moments = BuildClipStarts(duration, effectiveDuration, request.ClipCount)
                .Select(start => new RosyMoment(start, 50, "Balanced coverage"))
                .ToArray();
        }
        var subtitleByMoment = new Dictionary<int, string>();
        var semanticRanked = false;
        if (request.SemanticRanking && CaptionsAvailable && semanticRanker is not null)
        {
            try
            {
                await reportProgress(0, request.ClipCount, "Ella is reading candidate transcripts");
                var candidateSubtitles = await CreateSubtitleFilesAsync(
                    source,
                    moments.Select((moment, index) => new RosyTranscriptionWindow(
                        index, moment.StartSeconds, effectiveDuration, 100 + index)).ToArray(),
                    outputDirectory, sourceSubtitle, cancellationToken);
                var candidates = new List<RosySemanticCandidate>();
                for (var index = 0; index < moments.Count; ++index)
                {
                    if (!candidateSubtitles.TryGetValue(index, out var subtitle))
                    {
                        continue;
                    }
                    subtitleByMoment[index] = subtitle;
                    candidates.Add(new RosySemanticCandidate(
                        index, moments[index].StartSeconds, moments[index].Score,
                        ReadSubtitleText(subtitle)));
                }
                if (candidates.Count >= request.ClipCount)
                {
                    await reportProgress(0, request.ClipCount, "Ella is ranking the strongest ideas");
                    var rankedIds = await semanticRanker(candidates, cancellationToken);
                    var ordered = rankedIds
                        .Where(id => id >= 0 && id < moments.Count)
                        .Distinct()
                        .Select(id => (Id: id, Moment: moments[id]))
                        .Take(request.ClipCount)
                        .ToList();
                    foreach (var fallback in Enumerable.Range(0, moments.Count))
                    {
                        if (ordered.Count == request.ClipCount)
                        {
                            break;
                        }
                        if (ordered.All(item => item.Id != fallback))
                        {
                            ordered.Add((fallback, moments[fallback]));
                        }
                    }
                    moments = ordered
                        .Select(item => item.Moment with
                        {
                            Reason = "Ella semantic pick · " + item.Moment.Reason
                        })
                        .ToArray();
                    subtitleByMoment = ordered
                        .Select((item, newIndex) => new { newIndex, item.Id })
                        .Where(item => subtitleByMoment.ContainsKey(item.Id))
                        .ToDictionary(item => item.newIndex, item => subtitleByMoment[item.Id]);
                    semanticRanked = true;
                }
            }
            catch (BackendUnavailableException)
            {
                moments = moments.Take(request.ClipCount).ToArray();
                subtitleByMoment.Clear();
            }
            catch (JsonException)
            {
                moments = moments.Take(request.ClipCount).ToArray();
                subtitleByMoment.Clear();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                moments = moments.Take(request.ClipCount).ToArray();
                subtitleByMoment.Clear();
            }
        }
        else
        {
            moments = moments.Take(request.ClipCount).ToArray();
        }

        if (request.Captions && WhisperAvailable)
        {
            await reportProgress(
                0, request.ClipCount,
                $"Creating precise word-timed captions with Whisper GPU for {moments.Count} clips");
            var generated = await CreateSubtitleFilesAsync(
                source,
                moments.Select((moment, index) => new RosyTranscriptionWindow(
                    index, moment.StartSeconds, effectiveDuration, index + 1)).ToArray(),
                outputDirectory, null, cancellationToken);
            foreach (var (index, subtitle) in generated)
            {
                subtitleByMoment[index] = subtitle;
            }
        }
        else if (request.Captions && CaptionsAvailable)
        {
            var missingWindows = Enumerable.Range(0, moments.Count)
                .Where(index => !subtitleByMoment.ContainsKey(index))
                .Select(index => new RosyTranscriptionWindow(
                    index, moments[index].StartSeconds, effectiveDuration, index + 1))
                .ToArray();
            if (missingWindows.Length > 0)
            {
                await reportProgress(
                    0, request.ClipCount,
                    $"Transcribing {missingWindows.Length} clip{(missingWindows.Length == 1 ? string.Empty : "s")} in one Whisper pass");
                var generated = await CreateSubtitleFilesAsync(
                    source, missingWindows, outputDirectory, sourceSubtitle, cancellationToken);
                foreach (var (index, subtitle) in generated)
                {
                    subtitleByMoment[index] = subtitle;
                }
            }
        }

        var titlePath = Path.Combine(outputDirectory, "rosy-title.txt");
        await File.WriteAllTextAsync(
            titlePath, RosyTitleCard.Format(sourceTitle), cancellationToken);
        var clips = new List<RosyClip>(moments.Count);
        try
        {
            for (var index = 0; index < moments.Count; ++index)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await reportProgress(
                    index, moments.Count, $"Rendering clip {index + 1} of {moments.Count}");
                var outputPath = Path.Combine(outputDirectory, $"rosy-clip-{index + 1:00}.mp4");
                string? subtitlePath = null;
                if (request.Captions && subtitleByMoment.TryGetValue(index, out var rankedSubtitle))
                {
                    subtitlePath = rankedSubtitle;
                }
                var transcriptWords = subtitlePath is not null
                    ? RosyTranscriptParser.ParseSrt(
                        await File.ReadAllTextAsync(subtitlePath, cancellationToken))
                    : [];
                await reportProgress(
                    index, moments.Count, $"Editing pacing for clip {index + 1}");
                var silences = editingOptions.RemoveDeadAir
                    ? await new RosySilenceDetector(_ffmpegPath).DetectAsync(
                        source, moments[index].StartSeconds, effectiveDuration,
                        RosyPresetConfig.Resolve(editingOptions), cancellationToken)
                    : [];
                var subjectTrack = editingOptions.SmartReframe
                    ? await new RosySubjectTracker(_ffmpegPath).TrackAsync(
                        source, moments[index].StartSeconds, effectiveDuration, cancellationToken)
                    : [];
                var editPlan = RosyEditPlanner.Build(
                    moments[index].StartSeconds, effectiveDuration, transcriptWords,
                    silences, subjectTrack, sourceGeometry.Width, sourceGeometry.Height,
                    editingOptions);
                string? captionPath = null;
                if (request.Captions && editPlan.CaptionEvents.Count > 0)
                {
                    captionPath = Path.Combine(outputDirectory, $"rosy-caption-{index + 1:00}.ass");
                    await RosyCaptionEngine.WriteAssAsync(
                        captionPath, editPlan.CaptionEvents, editingOptions, cancellationToken);
                }
                var renderer = await new RosyRenderer(_ffmpegPath).RenderAsync(
                    source, editPlan, outputPath, captionPath, titlePath,
                    sourceHasAudio, cancellationToken);
                var thumbnailPath = Path.Combine(
                    outputDirectory, $"rosy-clip-{index + 1:00}-preview.jpg");
                var previewPath = Path.Combine(
                    outputDirectory, $"rosy-clip-{index + 1:00}-preview.gif");
                await Task.WhenAll(
                    CreateThumbnailAsync(outputPath, thumbnailPath, cancellationToken),
                    CreateAnimatedPreviewAsync(outputPath, previewPath, cancellationToken));
                clips.Add(new RosyClip(
                    index + 1, editPlan.SourceStartSeconds, editPlan.FinalDurationSeconds,
                    moments[index].Score, moments[index].Reason,
                    captionPath is not null, outputPath,
                    File.Exists(thumbnailPath) ? thumbnailPath : string.Empty,
                    File.Exists(previewPath) ? previewPath : string.Empty,
                    editPlan.Debug with { Renderer = renderer }));
                await reportProgress(
                    index + 1, moments.Count, $"Finished clip {index + 1} of {moments.Count}");
            }
        }
        catch
        {
            if (Directory.Exists(outputDirectory) && !Directory.EnumerateFileSystemEntries(outputDirectory).Any())
            {
                Directory.Delete(outputDirectory);
            }
            throw;
        }

        foreach (var subtitle in Directory.EnumerateFiles(outputDirectory, "*.srt"))
        {
            File.Delete(subtitle);
        }
        File.Delete(titlePath);
        return new RosyResult(
            jobId, outputDirectory, duration, clips.Any(clip => clip.Captions),
            semanticRanked, clips);
    }

    internal static IReadOnlyList<double> BuildClipStarts(
        double sourceDuration,
        double clipDuration,
        int requestedCount)
    {
        if (sourceDuration <= clipDuration || requestedCount <= 1)
        {
            return [0.0];
        }

        var available = sourceDuration - clipDuration;
        var starts = new List<double>(requestedCount);
        for (var index = 0; index < requestedCount; ++index)
        {
            starts.Add(available * index / (requestedCount - 1));
        }
        return starts;
    }

    internal static IReadOnlyList<RosyMoment> BuildSmartMoments(
        double sourceDuration,
        double clipDuration,
        int requestedCount,
        IReadOnlyList<double> perSecondEnergy)
    {
        if (perSecondEnergy.Count == 0 || sourceDuration <= clipDuration)
        {
            return [new RosyMoment(0.0, 50, "Complete source")];
        }

        var candidateCount = Math.Clamp(requestedCount * 5, requestedCount, 30);
        var available = Math.Max(0.0, sourceDuration - clipDuration);
        var candidates = new List<(double Start, double Energy, double Peak, double Silence)>();
        for (var index = 0; index < candidateCount; ++index)
        {
            var start = candidateCount == 1 ? 0.0 : available * index / (candidateCount - 1);
            var firstSecond = Math.Clamp((int)Math.Floor(start), 0, perSecondEnergy.Count - 1);
            var lastSecond = Math.Clamp(
                (int)Math.Ceiling(start + clipDuration), firstSecond + 1, perSecondEnergy.Count);
            var window = perSecondEnergy.Skip(firstSecond).Take(lastSecond - firstSecond).ToArray();
            var energy = window.Average();
            var peak = window.Max();
            var silence = window.Count(value => value < 0.012) / (double)window.Length;
            candidates.Add((start, energy, peak, silence));
        }

        var minEnergy = candidates.Min(candidate => candidate.Energy);
        var maxEnergy = candidates.Max(candidate => candidate.Energy);
        var range = Math.Max(0.000001, maxEnergy - minEnergy);
        var ranked = candidates
            .Select(candidate => new
            {
                candidate.Start,
                candidate.Silence,
                Raw = (candidate.Energy - minEnergy) / range * 0.75 +
                      candidate.Peak * 0.25 - candidate.Silence * 0.6
            })
            .OrderByDescending(candidate => candidate.Raw)
            .ThenBy(candidate => candidate.Start)
            .ToArray();

        var selected = new List<RosyMoment>(requestedCount);
        foreach (var candidate in ranked)
        {
            if (selected.Any(moment =>
                    Math.Abs(moment.StartSeconds - candidate.Start) < clipDuration * 0.65))
            {
                continue;
            }
            var score = Math.Clamp((int)Math.Round(55.0 + candidate.Raw * 40.0), 1, 99);
            var reason = candidate.Silence < 0.05
                ? "Strong audio energy · no long silence"
                : "Strong audio energy · low silence";
            selected.Add(new RosyMoment(candidate.Start, score, reason));
            if (selected.Count == requestedCount)
            {
                break;
            }
        }

        foreach (var candidate in ranked)
        {
            if (selected.Count == requestedCount)
            {
                break;
            }
            if (selected.Any(moment => Math.Abs(moment.StartSeconds - candidate.Start) < 0.01))
            {
                continue;
            }
            var score = Math.Clamp((int)Math.Round(50.0 + candidate.Raw * 35.0), 1, 95);
            selected.Add(new RosyMoment(candidate.Start, score, "Best remaining audio moment"));
        }

        return selected.OrderByDescending(moment => moment.Score).ToArray();
    }

    internal static string ValidateSource(string source)
    {
        source = source.Trim();
        if (File.Exists(source))
        {
            return Path.GetFullPath(source);
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https")
        {
            return uri.AbsoluteUri;
        }

        throw new BackendUnavailableException(
            "rosy_source_not_found",
            "Choose a local video or paste a YouTube or direct media link.");
    }

    internal static bool IsYouTubeUrl(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            return false;
        }
        var host = uri.Host.ToLowerInvariant();
        return host == "youtu.be" || host == "youtube.com" ||
               host.EndsWith(".youtube.com", StringComparison.Ordinal);
    }

    private async Task<ResolvedSource> ResolveSourceAsync(
        string source,
        string outputDirectory,
        Func<int, int, string, Task> reportProgress,
        CancellationToken cancellationToken)
    {
        if (!IsYouTubeUrl(source))
        {
            var title = Uri.TryCreate(source, UriKind.Absolute, out var directUri) &&
                        directUri.Scheme is "http" or "https"
                ? Path.GetFileNameWithoutExtension(directUri.LocalPath)
                : Path.GetFileNameWithoutExtension(source);
            return new ResolvedSource(
                source, false, null,
                string.IsNullOrWhiteSpace(title) ? "Rosy clip" : title);
        }
        if (_ytDlpPath is null)
        {
            throw new BackendUnavailableException(
                "rosy_youtube_import_unavailable",
                "Rosy needs yt-dlp to import YouTube links.");
        }

        await reportProgress(0, 1, "Importing the YouTube video");
        var outputTemplate = Path.Combine(outputDirectory, "youtube-source.%(ext)s");
        var startInfo = new ProcessStartInfo(_ytDlpPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "--no-playlist", "--restrict-filenames",
                     "--newline", "--progress", "--progress-delta", "0.5",
                     "--progress-template",
                     "download:ROSY_PROGRESS|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s",
                     "--merge-output-format", "mp4", "--format",
                     "b[height<=720][ext=mp4]/bv[height<=720][ext=mp4]+ba[ext=m4a]/bv[height<=720]+ba/b[height<=720]/b",
                     "--print", "after_move:ROSY_TITLE|%(title)s",
                     "--output", outputTemplate
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        if (_nodePath is not null)
        {
            startInfo.ArgumentList.Add("--js-runtimes");
            startInfo.ArgumentList.Add($"node:{_nodePath}");
        }
        startInfo.ArgumentList.Add(source);
        try
        {
            var result = await RunYouTubeDownloadAsync(
                startInfo, reportProgress, cancellationToken);
            var downloaded = Directory.EnumerateFiles(outputDirectory, "youtube-source.*")
                .Where(path => !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                .Where(path => !path.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
                .Where(path => !path.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => new FileInfo(path).Length)
                .FirstOrDefault();
            if (result.ExitCode != 0 || downloaded is null || new FileInfo(downloaded).Length == 0)
            {
                throw new BackendUnavailableException(
                    "rosy_youtube_import_failed", TrimDiagnostic(result.StandardError));
            }
            await reportProgress(0, 1, "Loading timed captions when available");
            await TryDownloadYouTubeSubtitleAsync(source, outputDirectory, cancellationToken);
            var subtitle = Directory.EnumerateFiles(outputDirectory, "youtube-source*.srt")
                .OrderBy(path => path.Contains(".en.", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenByDescending(path => new FileInfo(path).Length)
                .FirstOrDefault(path => new FileInfo(path).Length > 0);
            var title = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .LastOrDefault(line => line.StartsWith("ROSY_TITLE|", StringComparison.Ordinal))?
                ["ROSY_TITLE|".Length..].Trim();
            return new ResolvedSource(
                downloaded, true, subtitle,
                string.IsNullOrWhiteSpace(title) ? "YouTube clip" : title);
        }
        catch
        {
            foreach (var path in Directory.EnumerateFiles(outputDirectory, "youtube-source.*"))
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            throw;
        }
    }

    private async Task TryDownloadYouTubeSubtitleAsync(
        string source,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        if (_ytDlpPath is null)
        {
            return;
        }
        var startInfo = new ProcessStartInfo(_ytDlpPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "--no-playlist", "--skip-download", "--write-subs", "--write-auto-subs",
                     "--sub-langs", "en-orig,en", "--sub-format", "srt/best", "--convert-subs", "srt",
                     "--output", Path.Combine(outputDirectory, "youtube-source.%(ext)s")
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        if (_nodePath is not null)
        {
            startInfo.ArgumentList.Add("--js-runtimes");
            startInfo.ArgumentList.Add($"node:{_nodePath}");
        }
        startInfo.ArgumentList.Add(source);
        try
        {
            _ = await RunProcessAsync(startInfo, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Captions are best-effort. A subtitle provider failure must never discard the video.
        }
    }

    internal static bool TryParseDownloadProgress(
        string line, out RosyDownloadProgress progress)
    {
        progress = new RosyDownloadProgress(0, 0, 0, 0);
        const string marker = "ROSY_PROGRESS|";
        var markerIndex = line.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return false;
        }
        var fields = line[(markerIndex + marker.Length)..].Split('|');
        if (fields.Length < 5 || !TryParseLong(fields[0], out var downloaded))
        {
            return false;
        }
        _ = TryParseLong(fields[1], out var total);
        if (total <= 0)
        {
            _ = TryParseLong(fields[2], out total);
        }
        _ = double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture,
                            out var speed);
        _ = int.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture,
                         out var eta);
        progress = new RosyDownloadProgress(
            Math.Max(0, downloaded), Math.Max(0, total), Math.Max(0, speed), Math.Max(0, eta));
        return true;
    }

    internal static string FormatDownloadStatus(RosyDownloadProgress progress)
    {
        var amount = progress.TotalBytes > 0
            ? $"{FormatBytes(progress.DownloadedBytes)} / {FormatBytes(progress.TotalBytes)}"
            : FormatBytes(progress.DownloadedBytes);
        var speed = progress.BytesPerSecond > 0
            ? $" • {FormatBytes((long)progress.BytesPerSecond)}/s"
            : string.Empty;
        var eta = progress.EtaSeconds > 0
            ? $" • {FormatEta(progress.EtaSeconds)} left"
            : string.Empty;
        return $"Downloading 720p YouTube video • {amount}{speed}{eta}";
    }

    private static bool TryParseLong(string value, out long parsed)
    {
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
        {
            return true;
        }
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                            out var floating) && floating is >= 0 and <= long.MaxValue)
        {
            parsed = (long)floating;
            return true;
        }
        parsed = 0;
        return false;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var amount = (double)Math.Max(0, bytes);
        var unit = 0;
        while (amount >= 1024.0 && unit < units.Length - 1)
        {
            amount /= 1024.0;
            ++unit;
        }
        return unit == 0 ? $"{amount:0} {units[unit]}" : $"{amount:0.0} {units[unit]}";
    }

    private static string FormatEta(int seconds)
    {
        var duration = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return duration.TotalHours >= 1.0
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private static async Task<ProcessResult> RunYouTubeDownloadAsync(
        ProcessStartInfo startInfo,
        Func<int, int, string, Task> reportProgress,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new BackendUnavailableException(
                "rosy_process_failed", $"Could not start {startInfo.FileName}.");
        }

        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        var standardOutput = new StringBuilder();
        var highestPercent = 2;
        try
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                standardOutput.AppendLine(line);
                if (!TryParseDownloadProgress(line, out var download))
                {
                    continue;
                }
                var measuredPercent = download.TotalBytes > 0
                    ? Math.Clamp((int)Math.Round(
                        download.DownloadedBytes * 100.0 / download.TotalBytes), 2, 98)
                    : 2;
                highestPercent = Math.Max(highestPercent, measuredPercent);
                await reportProgress(highestPercent, 100, FormatDownloadStatus(download));
            }
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            throw;
        }
        return new ProcessResult(
            process.ExitCode, standardOutput.ToString(), await standardError);
    }

    private async Task<double> ProbeDurationAsync(string source, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffprobePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-v", "error", "-show_entries", "format=duration", "-of",
                     "default=noprint_wrappers=1:nokey=1", source
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0 ||
            !double.TryParse(result.StandardOutput.Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var duration))
        {
            throw new BackendUnavailableException(
                "rosy_probe_failed", TrimDiagnostic(result.StandardError));
        }
        return duration;
    }

    private async Task<bool> ProbeHasAudioAsync(string source, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffprobePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-v", "error", "-select_streams", "a:0", "-show_entries",
                     "stream=index", "-of", "csv=p=0", source
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var result = await RunProcessAsync(startInfo, cancellationToken);
        return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StandardOutput);
    }

    private async Task<VideoGeometry> ProbeVideoGeometryAsync(
        string source, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffprobePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-v", "error", "-select_streams", "v:0", "-show_entries",
                     "stream=width,height", "-of", "json", source
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0)
        {
            return new VideoGeometry(0, 0);
        }
        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            if (!document.RootElement.TryGetProperty("streams", out var streams) ||
                streams.ValueKind != JsonValueKind.Array || streams.GetArrayLength() == 0)
            {
                return new VideoGeometry(0, 0);
            }
            var stream = streams[0];
            return new VideoGeometry(
                stream.TryGetProperty("width", out var width) ? width.GetInt32() : 0,
                stream.TryGetProperty("height", out var height) ? height.GetInt32() : 0);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new VideoGeometry(0, 0);
        }
    }

    private async Task RenderVerticalClipAsync(
        string source,
        double startSeconds,
        double durationSeconds,
        string outputPath,
        string? subtitlePath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var videoFilter =
            "[0:v]split=2[bgsrc][fgsrc];" +
            "[bgsrc]scale=1080:1920:force_original_aspect_ratio=increase," +
            "crop=1080:1920,boxblur=20:2[bg];" +
            "[fgsrc]scale=1080:1920:force_original_aspect_ratio=decrease[fg];" +
            "[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1";
        if (subtitlePath is not null)
        {
            videoFilter += ",ass='" + EscapeFilterPath(subtitlePath) + "'";
        }
        videoFilter += "[v]";
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-ss",
                     startSeconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", source,
                     "-t", durationSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                     "-filter_complex", videoFilter, "-map", "[v]", "-map", "0:a?",
                     "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-c:a", "aac",
                     "-b:a", "160k", "-movflags", "+faststart", "-y", outputPath
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0 || !File.Exists(outputPath))
        {
            throw new BackendUnavailableException(
                "rosy_render_failed", TrimDiagnostic(result.StandardError));
        }
    }

    private async Task<IReadOnlyDictionary<int, string>> CreateSubtitleFilesAsync(
        string source,
        IReadOnlyList<RosyTranscriptionWindow> windows,
        string outputDirectory,
        string? sourceSubtitlePath,
        CancellationToken cancellationToken)
    {
        var subtitles = new Dictionary<int, string>();
        if (windows.Count == 0)
        {
            return subtitles;
        }
        if (sourceSubtitlePath is not null && File.Exists(sourceSubtitlePath))
        {
            var sourceSrt = await File.ReadAllTextAsync(sourceSubtitlePath, cancellationToken);
            foreach (var window in windows)
            {
                var clippedSrt = SliceSrt(
                    sourceSrt, window.StartSeconds, window.DurationSeconds);
                if (string.IsNullOrWhiteSpace(clippedSrt))
                {
                    continue;
                }
                var subtitlePath = Path.Combine(
                    outputDirectory, $"rosy-caption-{window.OutputIndex:00}.srt");
                await File.WriteAllTextAsync(
                    subtitlePath, clippedSrt, cancellationToken);
                subtitles[window.Key] = subtitlePath;
            }
            return subtitles;
        }
        if (_whisperPath is null || _whisperModel is null)
        {
            return subtitles;
        }

        var audioFiles = new List<(RosyTranscriptionWindow Window, string Path)>();
        try
        {
            foreach (var window in windows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var audioPath = Path.Combine(
                    outputDirectory, $"caption-audio-{window.OutputIndex:00}.wav");
                var extract = new ProcessStartInfo(_ffmpegPath)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var argument in new[]
                         {
                             "-hide_banner", "-loglevel", "error", "-ss",
                             window.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                             "-i", source, "-t",
                             window.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                             "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-y",
                             audioPath
                         })
                {
                    extract.ArgumentList.Add(argument);
                }
                var extraction = await RunProcessAsync(extract, cancellationToken);
                if (extraction.ExitCode == 0 && File.Exists(audioPath))
                {
                    audioFiles.Add((window, audioPath));
                }
            }
            if (audioFiles.Count == 0)
            {
                return subtitles;
            }

            var whisper = new ProcessStartInfo(_whisperPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var transcriptionWorkers = Math.Clamp(audioFiles.Count, 1, 3);
            var transcriptionThreads = Math.Clamp(
                (Environment.ProcessorCount - 2) / transcriptionWorkers, 2, 8);
            foreach (var argument in new[]
                     {
                         "--model", _whisperModel, "--output-srt", "--no-prints",
                         "--language", "auto", "--max-len", "1", "--split-on-word",
                         "--device", "0", "--flash-attn",
                         "--processors", transcriptionWorkers.ToString(CultureInfo.InvariantCulture),
                         "--threads", transcriptionThreads.ToString(CultureInfo.InvariantCulture)
                     })
            {
                whisper.ArgumentList.Add(argument);
            }
            foreach (var audioFile in audioFiles)
            {
                whisper.ArgumentList.Add(audioFile.Path);
            }
            var transcription = await RunProcessAsync(whisper, cancellationToken);
            if (transcription.ExitCode != 0)
            {
                return subtitles;
            }
            foreach (var (window, audioPath) in audioFiles)
            {
                var generatedPath = audioPath + ".srt";
                if (!File.Exists(generatedPath) || new FileInfo(generatedPath).Length == 0)
                {
                    continue;
                }
                var subtitlePath = Path.Combine(
                    outputDirectory, $"rosy-caption-{window.OutputIndex:00}.srt");
                File.Move(generatedPath, subtitlePath, overwrite: true);
                subtitles[window.Key] = subtitlePath;
            }
            return subtitles;
        }
        finally
        {
            foreach (var (_, audioPath) in audioFiles)
            {
                File.Delete(audioPath);
                File.Delete(audioPath + ".srt");
            }
        }
    }

    private async Task CreateThumbnailAsync(
        string clipPath,
        string thumbnailPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-ss", "1", "-i", clipPath,
                     "-frames:v", "1", "-vf", "scale=216:384:force_original_aspect_ratio=decrease",
                     "-q:v", "3", "-y", thumbnailPath
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0)
        {
            File.Delete(thumbnailPath);
        }
    }

    private async Task CreateAnimatedPreviewAsync(
        string clipPath,
        string previewPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-i", clipPath, "-vf",
                     "fps=5,scale=144:256:force_original_aspect_ratio=decrease:flags=bilinear," +
                     "split[a][b];[a]palettegen=max_colors=64[p];[b][p]paletteuse=dither=bayer",
                     "-loop", "0", "-y", previewPath
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        try
        {
            var result = await RunProcessAsync(startInfo, cancellationToken);
            if (result.ExitCode != 0)
            {
                File.Delete(previewPath);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            File.Delete(previewPath);
        }
    }

    internal static string SliceSrt(string sourceSrt, double clipStartSeconds, double clipDurationSeconds)
    {
        var clipEndSeconds = clipStartSeconds + clipDurationSeconds;
        var output = new StringBuilder();
        var outputIndex = 1;
        string? previousText = null;
        var blocks = sourceSrt.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var timingIndex = Array.FindIndex(lines, line => line.Contains(" --> ", StringComparison.Ordinal));
            if (timingIndex < 0)
            {
                continue;
            }
            var timing = lines[timingIndex].Split(" --> ", StringSplitOptions.TrimEntries);
            if (timing.Length != 2 || !TryParseSrtTime(timing[0], out var cueStart) ||
                !TryParseSrtTime(timing[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], out var cueEnd) ||
                cueEnd <= clipStartSeconds || cueStart >= clipEndSeconds)
            {
                continue;
            }
            var text = WebUtility.HtmlDecode(string.Join(' ', lines.Skip(timingIndex + 1)));
            text = Regex.Replace(text, "<[^>]+>", string.Empty);
            text = Regex.Replace(text, @"\s+", " ").Trim();
            if (text.Length == 0 || string.Equals(text, previousText, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            previousText = text;
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var groups = words.Chunk(5).Select(wordsInGroup => string.Join(' ', wordsInGroup)).ToArray();
            var localStart = Math.Max(0, cueStart - clipStartSeconds);
            var localEnd = Math.Min(clipDurationSeconds, cueEnd - clipStartSeconds);
            var groupDuration = Math.Max(0.12, (localEnd - localStart) / Math.Max(1, groups.Length));
            for (var groupIndex = 0; groupIndex < groups.Length; ++groupIndex)
            {
                var groupStart = Math.Min(localEnd, localStart + groupIndex * groupDuration);
                var groupEnd = groupIndex == groups.Length - 1
                    ? localEnd
                    : Math.Min(localEnd, localStart + (groupIndex + 1) * groupDuration);
                if (groupEnd <= groupStart)
                {
                    continue;
                }
                output.Append(outputIndex++).Append('\n')
                    .Append(FormatSrtTime(groupStart)).Append(" --> ").Append(FormatSrtTime(groupEnd))
                    .Append('\n').Append(groups[groupIndex].ToUpperInvariant()).Append("\n\n");
            }
        }
        return output.ToString();
    }

    private static bool TryParseSrtTime(string value, out double seconds)
    {
        seconds = 0;
        var normalized = value.Trim().Replace('.', ',');
        if (!TimeSpan.TryParseExact(
                normalized, @"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture,
                TimeSpanStyles.None, out var parsed))
        {
            return false;
        }
        seconds = parsed.TotalSeconds;
        return true;
    }

    private static string FormatSrtTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00},{time.Milliseconds:000}";
    }

    internal static string EscapeFilterPath(string path) =>
        path.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(":", "\\:", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal);

    internal static string ReadSubtitleText(string path)
    {
        var lines = File.ReadAllLines(path);
        return string.Join(' ', lines.Where(line =>
            !string.IsNullOrWhiteSpace(line) &&
            !int.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
            !line.Contains(" --> ", StringComparison.Ordinal))).Trim();
    }

    private async Task<IReadOnlyList<double>> ExtractAudioEnvelopeAsync(
        string source,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-i", source, "-vn", "-ac", "1",
                     "-ar", "8000", "-f", "s16le", "-"
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new BackendUnavailableException(
                "rosy_audio_analysis_failed", "Rosy could not start audio analysis.");
        }

        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        var energy = new List<double>();
        var buffer = new byte[32768];
        long sumSquares = 0;
        var sampleCount = 0;
        byte? leftover = null;
        try
        {
            while (true)
            {
                var read = await process.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }
                var offset = 0;
                if (leftover.HasValue && read > 0)
                {
                    var sample = (short)(leftover.Value | buffer[0] << 8);
                    sumSquares += (long)sample * sample;
                    ++sampleCount;
                    offset = 1;
                    leftover = null;
                }
                for (; offset + 1 < read; offset += 2)
                {
                    var sample = (short)(buffer[offset] | buffer[offset + 1] << 8);
                    sumSquares += (long)sample * sample;
                    ++sampleCount;
                    if (sampleCount == 8000)
                    {
                        energy.Add(Math.Sqrt(sumSquares / 8000.0) / short.MaxValue);
                        sumSquares = 0;
                        sampleCount = 0;
                    }
                }
                if (offset < read)
                {
                    leftover = buffer[offset];
                }
            }
            if (sampleCount > 0)
            {
                energy.Add(Math.Sqrt(sumSquares / (double)sampleCount) / short.MaxValue);
            }
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            throw;
        }
        var diagnostic = await standardError;
        if (process.ExitCode != 0 || energy.Count == 0)
        {
            throw new BackendUnavailableException(
                "rosy_audio_analysis_failed", TrimDiagnostic(diagnostic));
        }
        return energy;
    }

    private static async Task<ProcessResult> RunProcessAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new BackendUnavailableException(
                "rosy_process_failed", $"Could not start {startInfo.FileName}.");
        }

        var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            throw;
        }

        return new ProcessResult(
            process.ExitCode, await standardOutput, await standardError);
    }

    private static string TrimDiagnostic(string diagnostic)
    {
        diagnostic = diagnostic.Trim();
        if (diagnostic.Length > 4000)
        {
            diagnostic = diagnostic[^4000..];
        }
        return string.IsNullOrWhiteSpace(diagnostic)
            ? "Rosy could not process this video source."
            : diagnostic;
    }

    private static string? FindExecutable(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        return path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }

    private static string? FindConfiguredExecutable(string? configured, string fallbackName)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }
        var fromPath = FindExecutable(fallbackName);
        if (fromPath is not null)
        {
            return fromPath;
        }
        var userLocal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "bin", fallbackName);
        return File.Exists(userLocal) ? userLocal : null;
    }

    private sealed class ResolvedSource(
        string path, bool deleteOnDispose, string? subtitlePath, string title) : IAsyncDisposable
    {
        public string Path { get; } = path;
        public string? SubtitlePath { get; } = subtitlePath;
        public string Title { get; } = title;

        public ValueTask DisposeAsync()
        {
            if (deleteOnDispose)
            {
                File.Delete(Path);
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
    private sealed record VideoGeometry(int Width, int Height);
    private sealed record RosyTranscriptionWindow(
        int Key, double StartSeconds, double DurationSeconds, int OutputIndex);
}

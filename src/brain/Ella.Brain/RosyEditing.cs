using System.Globalization;
using System.Net;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Ella.Brain;

internal sealed record RosyEditingOptions(
    string Preset,
    string CaptionStyle,
    string CaptionAnimation,
    string CaptionPosition,
    int CaptionWordsPerGroup,
    string CaptionHighlightColor,
    bool SmartReframe,
    bool RemoveDeadAir,
    string FillerCleanup,
    string ZoomPreset,
    bool KeywordEmphasis,
    string FramingMode = "Adaptive")
{
    public static RosyEditingOptions TikTok { get; } = new(
        "TIKTOK", "TikTok Dynamic", "Pop", "Lower Center", 4, "#39E75F",
        true, true, "Light", "Subtle", true, "Adaptive");
}

internal sealed record RosyPresetConfig(
    string Name,
    double SilenceThresholdDb,
    double MinimumSilenceDuration,
    double MaximumPauseToKeep,
    double CutIntervalSeconds,
    double ZoomScale,
    int CaptionWordsPerGroup,
    bool StrongHook)
{
    public static RosyPresetConfig Resolve(RosyEditingOptions options)
    {
        var preset = (options.Preset ?? string.Empty).Trim().ToUpperInvariant();
        var config = preset switch
        {
            "CLEAN" => new RosyPresetConfig("CLEAN", -38, 0.95, 0.55, 9.0, 1.05, 5, false),
            "PODCAST" => new RosyPresetConfig("PODCAST", -38, 0.8, 0.45, 8.0, 1.06, 5, false),
            "GAMING" => new RosyPresetConfig("GAMING", -34, 0.55, 0.25, 4.5, 1.12, 3, true),
            "AGGRESSIVE VIRAL" => new RosyPresetConfig(
                "AGGRESSIVE VIRAL", -33, 0.45, 0.18, 3.8, 1.16, 3, true),
            _ => new RosyPresetConfig("TIKTOK", -35, 0.65, 0.32, 6.0, 1.09, 4, true)
        };
        return config with
        {
            CaptionWordsPerGroup = Math.Clamp(
                options.CaptionWordsPerGroup > 0
                    ? options.CaptionWordsPerGroup
                    : config.CaptionWordsPerGroup, 2, 5)
        };
    }
}

internal sealed record RosyTranscriptWord(string Text, double StartSeconds, double EndSeconds);
internal sealed record RosySubjectSample(double TimeSeconds, double CenterX, double Confidence);
internal sealed record RosySilenceRange(double StartSeconds, double EndSeconds)
{
    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);
}

internal sealed record RosyTimelineSegment(
    double SourceStartSeconds,
    double SourceEndSeconds,
    double OutputStartSeconds,
    double OutputEndSeconds,
    double SubjectCenterX,
    double ZoomScale,
    string FramingMode);

internal sealed record RosyCaptionEvent(
    double StartSeconds,
    double EndSeconds,
    IReadOnlyList<RosyTranscriptWord> Words,
    int HighlightedWord,
    bool Emphasized);

internal sealed record RosyEditDebug(
    double OriginalStartSeconds,
    double OriginalEndSeconds,
    double FinalDurationSeconds,
    double RemovedSilenceSeconds,
    string TrackingMode,
    int CaptionWords,
    int CaptionEvents,
    int ZoomEvents,
    int Cuts,
    double HookAdjustmentSeconds,
    string Renderer,
    string FramingMode = "Adaptive");

internal sealed record RosyEditPlan(
    double SourceStartSeconds,
    double SourceEndSeconds,
    double FinalDurationSeconds,
    IReadOnlyList<RosyTimelineSegment> Segments,
    IReadOnlyList<RosyCaptionEvent> CaptionEvents,
    IReadOnlyList<RosySilenceRange> SilenceRemovals,
    RosyEditDebug Debug);

internal static class RosyTranscriptParser
{
    private static readonly Regex TagPattern = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    public static IReadOnlyList<RosyTranscriptWord> ParseSrt(string srt)
    {
        var output = new List<RosyTranscriptWord>();
        var blocks = srt.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries |
                                                   StringSplitOptions.TrimEntries);
            var timingIndex = Array.FindIndex(lines, line => line.Contains(" --> ", StringComparison.Ordinal));
            if (timingIndex < 0)
            {
                continue;
            }
            var timing = lines[timingIndex].Split(" --> ", StringSplitOptions.TrimEntries);
            if (timing.Length != 2 || !TryParseSrtTime(timing[0], out var start) ||
                !TryParseSrtTime(timing[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], out var end) ||
                end <= start)
            {
                continue;
            }
            var text = WebUtility.HtmlDecode(string.Join(' ', lines.Skip(timingIndex + 1)));
            text = WhitespacePattern.Replace(TagPattern.Replace(text, string.Empty), " ").Trim();
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                continue;
            }
            // SRT is often sentence timed. Distributing by character weight is a much closer
            // fallback than flashing a complete sentence for the entire cue.
            var weights = words.Select(word => Math.Max(1, word.Trim('.', ',', '!', '?').Length)).ToArray();
            var totalWeight = Math.Max(1, weights.Sum());
            var cursor = start;
            for (var index = 0; index < words.Length; ++index)
            {
                var wordEnd = index == words.Length - 1
                    ? end
                    : cursor + (end - start) * weights[index] / totalWeight;
                output.Add(new RosyTranscriptWord(words[index], cursor, wordEnd));
                cursor = wordEnd;
            }
        }
        return output;
    }

    private static bool TryParseSrtTime(string value, out double seconds)
    {
        seconds = 0;
        if (!TimeSpan.TryParseExact(value.Trim().Replace('.', ','), @"hh\:mm\:ss\,fff",
                CultureInfo.InvariantCulture, TimeSpanStyles.None, out var parsed))
        {
            return false;
        }
        seconds = parsed.TotalSeconds;
        return true;
    }
}

internal static class RosyCaptionEngine
{
    private static readonly HashSet<string> EmphasisWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "never", "insane", "failed", "free", "first", "secret", "worst", "best",
        "impossible", "truth", "mistake", "warning", "million", "billion"
    };

    public static IReadOnlyList<RosyCaptionEvent> BuildEvents(
        IReadOnlyList<RosyTranscriptWord> words,
        int wordsPerGroup,
        bool keywordEmphasis)
    {
        wordsPerGroup = Math.Clamp(wordsPerGroup, 2, 5);
        // YouTube's rolling and multi-speaker captions commonly contain cues whose
        // timestamps overlap. ASS renders every active cue, so passing those timings
        // through unchanged stacks several caption lines on top of one another.
        // Put all words into one chronological lane and let each word yield to the
        // next one before grouping them for the TikTok-style highlight effect.
        var orderedWords = words
            .Select((word, sourceOrder) => new { Word = word, SourceOrder = sourceOrder })
            .Where(item => IsRenderableWord(item.Word.Text) &&
                           item.Word.EndSeconds > item.Word.StartSeconds)
            .OrderBy(item => item.Word.StartSeconds)
            .ThenBy(item => item.SourceOrder)
            .Select(item => item.Word)
            .ToList();
        for (var index = orderedWords.Count - 1; index > 0; --index)
        {
            var current = orderedWords[index];
            var previous = orderedWords[index - 1];
            if (Math.Abs(current.StartSeconds - previous.StartSeconds) <= 0.015 ||
                (NormalizeCaptionWord(current.Text) == NormalizeCaptionWord(previous.Text) &&
                 Math.Abs(current.StartSeconds - previous.StartSeconds) <= 0.12))
            {
                orderedWords.RemoveAt(index);
            }
        }

        var events = new List<RosyCaptionEvent>(orderedWords.Count);
        for (var groupStart = 0; groupStart < orderedWords.Count; groupStart += wordsPerGroup)
        {
            var group = orderedWords.Skip(groupStart).Take(wordsPerGroup).ToArray();
            for (var index = 0; index < group.Length; ++index)
            {
                var globalIndex = groupStart + index;
                var word = group[index];
                var end = word.EndSeconds;
                if (globalIndex + 1 < orderedWords.Count)
                {
                    end = Math.Min(end, orderedWords[globalIndex + 1].StartSeconds);
                }
                // Do not reintroduce overlap just to display a malformed zero-length cue.
                if (end - word.StartSeconds < 0.025)
                {
                    continue;
                }
                var normalized = Regex.Replace(group[index].Text, @"[^\p{L}\p{N}$]", string.Empty);
                var emphasized = keywordEmphasis &&
                    (EmphasisWords.Contains(normalized) || normalized.StartsWith('$') ||
                     normalized.Any(char.IsDigit) || IsAllCaps(normalized));
                events.Add(new RosyCaptionEvent(
                    word.StartSeconds,
                    end,
                    group, index, emphasized));
            }
        }
        return events;
    }

    private static bool IsRenderableWord(string value)
    {
        value = (value ?? string.Empty).Trim();
        return value.Length > 0 && value != ">>" &&
               value.Any(character => char.IsLetterOrDigit(character) || character == '$');
    }

    private static string NormalizeCaptionWord(string value) =>
        Regex.Replace(value ?? string.Empty, @"[^\p{L}\p{N}$]", string.Empty)
            .ToUpperInvariant();

    public static async Task WriteAssAsync(
        string path,
        IReadOnlyList<RosyCaptionEvent> events,
        RosyEditingOptions options,
        CancellationToken cancellationToken)
    {
        var fontSize = options.CaptionStyle.Equals("Clean", StringComparison.OrdinalIgnoreCase) ? 66 : 76;
        var margin = options.CaptionPosition.Contains("Center", StringComparison.OrdinalIgnoreCase) &&
                     !options.CaptionPosition.Contains("Lower", StringComparison.OrdinalIgnoreCase)
            ? 760 : 310;
        var highlight = ToAssColor(options.CaptionHighlightColor);
        var builder = new StringBuilder();
        builder.AppendLine("[Script Info]")
            .AppendLine("ScriptType: v4.00+")
            .AppendLine("PlayResX: 1080")
            .AppendLine("PlayResY: 1920")
            .AppendLine("WrapStyle: 2")
            .AppendLine("ScaledBorderAndShadow: yes")
            .AppendLine("[V4+ Styles]")
            .AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding")
            .Append("Style: Rosy,DejaVu Sans,").Append(fontSize)
            .Append(",&H00FFFFFF,&H00FFFFFF,&H00000000,&H70000000,-1,0,0,0,100,100,0,0,1,6,2,2,70,70,")
            .Append(margin).AppendLine(",1")
            .AppendLine("[Events]")
            .AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        foreach (var caption in events)
        {
            var animation = AnimationTag(options.CaptionAnimation, caption.Emphasized);
            var text = new StringBuilder(animation);
            for (var index = 0; index < caption.Words.Count; ++index)
            {
                if (index > 0)
                {
                    text.Append(' ');
                }
                var active = index == caption.HighlightedWord;
                text.Append(active ? $"{{\\c{highlight}\\b1" : "{\\c&H00FFFFFF&\\b1");
                if (active && caption.Emphasized)
                {
                    text.Append("\\fs92");
                }
                text.Append('}').Append(EscapeAss(caption.Words[index].Text.ToUpperInvariant()))
                    .Append("{\\rRosy}");
            }
            builder.Append("Dialogue: 0,").Append(FormatAssTime(caption.StartSeconds)).Append(',')
                .Append(FormatAssTime(caption.EndSeconds)).Append(",Rosy,,0,0,0,,")
                .AppendLine(text.ToString());
        }
        await File.WriteAllTextAsync(path, builder.ToString(), cancellationToken);
    }

    private static string AnimationTag(string animation, bool emphasized)
    {
        var selected = (animation ?? string.Empty).Trim().ToLowerInvariant();
        if (emphasized && selected == "none")
        {
            selected = "pop";
        }
        return selected switch
        {
            "pop" => "{\\fscx82\\fscy82\\t(0,110,\\fscx100\\fscy100)}",
            "scale" => "{\\fscx92\\fscy92\\t(0,150,\\fscx100\\fscy100)}",
            "bounce-lite" => "{\\fscx84\\fscy84\\t(0,85,\\fscx108\\fscy108)\\t(85,170,\\fscx100\\fscy100)}",
            _ => string.Empty
        };
    }

    private static bool IsAllCaps(string value) => value.Length >= 3 &&
        value.Any(char.IsLetter) && value.All(character => !char.IsLetter(character) || char.IsUpper(character));

    private static string EscapeAss(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("{", "\\{", StringComparison.Ordinal)
        .Replace("}", "\\}", StringComparison.Ordinal)
        .Replace("\n", "\\N", StringComparison.Ordinal);

    private static string ToAssColor(string value)
    {
        var match = Regex.Match(value ?? string.Empty, "^#?([0-9a-fA-F]{2})([0-9a-fA-F]{2})([0-9a-fA-F]{2})$");
        return match.Success
            ? $"&H00{match.Groups[3].Value}{match.Groups[2].Value}{match.Groups[1].Value}&"
            : "&H005FE739&";
    }

    private static string FormatAssTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds / 10:00}";
    }
}

internal static class RosyTitleCard
{
    public static string Format(string title)
    {
        var words = Regex.Replace(title ?? string.Empty, @"\s+", " ").Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return "ROSY CLIP";
        }
        const int lineLimit = 32;
        var lines = new List<string>(2);
        var current = new StringBuilder();
        var usedWords = 0;
        foreach (var word in words)
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > lineLimit)
            {
                lines.Add(current.ToString());
                current.Clear();
                if (lines.Count == 2)
                {
                    break;
                }
            }
            if (current.Length > 0)
            {
                current.Append(' ');
            }
            current.Append(word);
            ++usedWords;
        }
        if (current.Length > 0 && lines.Count < 2)
        {
            lines.Add(current.ToString());
        }
        var formatted = string.Join('\n', lines).ToUpperInvariant();
        return usedWords < words.Length ? formatted.TrimEnd('.', ' ') + "…" : formatted;
    }
}

internal static class RosyEditPlanner
{
    private static readonly HashSet<string> LightFillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "uh", "uhh", "um", "umm", "erm", "hmm"
    };
    private static readonly HashSet<string> HookWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "never", "why", "secret", "mistake", "failed", "free", "first", "insane",
        "truth", "problem", "result", "imagine", "but", "warning", "actually"
    };

    public static RosyEditPlan Build(
        double sourceStart,
        double duration,
        IReadOnlyList<RosyTranscriptWord> localWords,
        IReadOnlyList<RosySilenceRange> detectedSilences,
        IReadOnlyList<RosySubjectSample> subjectTrack,
        int sourceWidth,
        int sourceHeight,
        RosyEditingOptions options)
    {
        var config = RosyPresetConfig.Resolve(options);
        var hookOffset = SelectHookOffset(localWords, duration, config.StrongHook);
        var removals = new List<RosySilenceRange>();
        if (options.RemoveDeadAir)
        {
            foreach (var silence in detectedSilences)
            {
                var start = Math.Clamp(silence.StartSeconds, hookOffset, duration);
                var end = Math.Clamp(silence.EndSeconds, hookOffset, duration);
                if (end - start < config.MinimumSilenceDuration)
                {
                    continue;
                }
                if (start <= hookOffset + 0.12 || end >= duration - 0.12)
                {
                    removals.Add(new RosySilenceRange(start, end));
                }
                else
                {
                    var removable = (end - start) - config.MaximumPauseToKeep;
                    if (removable > 0.08)
                    {
                        var keepHalf = config.MaximumPauseToKeep / 2;
                        removals.Add(new RosySilenceRange(start + keepHalf, end - keepHalf));
                    }
                }
            }
        }
        if (!options.FillerCleanup.Equals("Off", StringComparison.OrdinalIgnoreCase))
        {
            var aggressive = options.FillerCleanup.Equals("Aggressive", StringComparison.OrdinalIgnoreCase);
            for (var index = 0; index < localWords.Count; ++index)
            {
                var normalized = NormalizeWord(localWords[index].Text);
                var remove = LightFillers.Contains(normalized);
                if (aggressive && index + 1 < localWords.Count)
                {
                    var pair = normalized + " " + NormalizeWord(localWords[index + 1].Text);
                    if (pair is "you know")
                    {
                        removals.Add(new RosySilenceRange(
                            Math.Max(hookOffset, localWords[index].StartSeconds - 0.035),
                            Math.Min(duration, localWords[index + 1].EndSeconds + 0.035)));
                        ++index;
                        continue;
                    }
                }
                if (remove && localWords[index].EndSeconds - localWords[index].StartSeconds >= 0.16)
                {
                    removals.Add(new RosySilenceRange(
                        Math.Max(hookOffset, localWords[index].StartSeconds - 0.025),
                        Math.Min(duration, localWords[index].EndSeconds + 0.025)));
                }
            }
        }
        removals = MergeRanges(removals, hookOffset, duration);
        var keptRanges = ComplementRanges(removals, hookOffset, duration)
            .Where(range => range.DurationSeconds >= 0.08)
            .ToList();
        if (keptRanges.Count == 0)
        {
            removals.Clear();
            keptRanges.Add(new RosySilenceRange(hookOffset, duration));
        }
        var cutRanges = SplitForFraming(keptRanges, localWords, config.CutIntervalSeconds);
        var framingMode = ResolveFramingMode(options.FramingMode, sourceWidth, sourceHeight);
        var timeline = new List<RosyTimelineSegment>(cutRanges.Count);
        var outputCursor = 0.0;
        for (var index = 0; index < cutRanges.Count; ++index)
        {
            var range = cutRanges[index];
            var emphasized = localWords.Any(word =>
                word.StartSeconds >= range.StartSeconds && word.StartSeconds < range.EndSeconds &&
                IsEmphasisWord(word.Text));
            var requestedZoom = options.ZoomPreset.Equals("Off", StringComparison.OrdinalIgnoreCase)
                ? 1.0
                : emphasized || index % 2 == 1
                    ? Math.Min(1.20, config.ZoomScale +
                        (options.ZoomPreset.Equals("Dynamic", StringComparison.OrdinalIgnoreCase) ? 0.04 : 0))
                    : 1.0;
            var zoom = framingMode switch
            {
                "Fit with Background" => 1.0,
                "Balanced" => Math.Min(1.06, requestedZoom),
                _ => requestedZoom
            };
            var tracked = subjectTrack
                .Where(sample => sample.TimeSeconds >= range.StartSeconds &&
                                 sample.TimeSeconds <= range.EndSeconds && sample.Confidence > 0.05)
                .ToArray();
            var centerX = tracked.Length == 0
                ? 0.5
                : Math.Clamp(tracked.Average(sample => sample.CenterX), 0.18, 0.82);
            timeline.Add(new RosyTimelineSegment(
                sourceStart + range.StartSeconds, sourceStart + range.EndSeconds,
                outputCursor, outputCursor + range.DurationSeconds, centerX, zoom, framingMode));
            outputCursor += range.DurationSeconds;
        }
        var mappedWords = MapWordsToOutput(localWords, timeline, sourceStart);
        var captions = RosyCaptionEngine.BuildEvents(mappedWords, config.CaptionWordsPerGroup,
            options.KeywordEmphasis);
        var removed = removals.Sum(range => range.DurationSeconds);
        var zoomEvents = timeline.Count(segment => segment.ZoomScale > 1.001);
        return new RosyEditPlan(
            sourceStart + hookOffset, sourceStart + duration, outputCursor, timeline, captions,
            removals,
            new RosyEditDebug(sourceStart, sourceStart + duration, outputCursor, removed,
                !options.SmartReframe ? "disabled" : subjectTrack.Any(sample => sample.Confidence > 0.05)
                    ? "local subject tracking" : "center fallback", mappedWords.Count,
                captions.Count, zoomEvents, Math.Max(0, timeline.Count - 1), hookOffset, "pending",
                framingMode));
    }

    internal static string ResolveFramingMode(string requested, int sourceWidth, int sourceHeight)
    {
        requested = (requested ?? string.Empty).Trim();
        if (requested.Equals("Full Portrait", StringComparison.OrdinalIgnoreCase))
        {
            return "Full Portrait";
        }
        if (requested.Equals("Fit with Background", StringComparison.OrdinalIgnoreCase))
        {
            return "Fit with Background";
        }
        if (requested.Equals("Balanced", StringComparison.OrdinalIgnoreCase))
        {
            return "Balanced";
        }
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            return "Balanced";
        }
        // Wide sources lose roughly two thirds of their picture when force-filled into 9:16.
        // Preserve context by default; portrait and nearly-square material can safely fill.
        return sourceWidth / (double)sourceHeight >= 1.15
            ? "Balanced"
            : "Full Portrait";
    }

    internal static double SelectHookOffset(
        IReadOnlyList<RosyTranscriptWord> words, double duration, bool enabled)
    {
        if (!enabled || words.Count == 0)
        {
            return 0;
        }
        var bestOffset = 0.0;
        var bestScore = 0;
        foreach (var word in words.Where(word => word.StartSeconds is >= 0.25 and <= 8.0))
        {
            var normalized = NormalizeWord(word.Text);
            var score = HookWords.Contains(normalized) ? 4 : 0;
            score += word.Text.Contains('?') ? 3 : 0;
            score += normalized.StartsWith('$') || normalized.Any(char.IsDigit) ? 2 : 0;
            if (score > bestScore)
            {
                bestScore = score;
                bestOffset = Math.Max(0, word.StartSeconds - 0.12);
            }
        }
        return bestScore >= 3 && duration - bestOffset >= 4 ? bestOffset : 0;
    }

    private static IReadOnlyList<RosyTranscriptWord> MapWordsToOutput(
        IReadOnlyList<RosyTranscriptWord> words,
        IReadOnlyList<RosyTimelineSegment> timeline,
        double sourceStart)
    {
        var mapped = new List<RosyTranscriptWord>();
        foreach (var word in words)
        {
            foreach (var segment in timeline)
            {
                var localStart = segment.SourceStartSeconds - sourceStart;
                var localEnd = segment.SourceEndSeconds - sourceStart;
                if (word.EndSeconds <= localStart || word.StartSeconds >= localEnd)
                {
                    continue;
                }
                var start = segment.OutputStartSeconds + Math.Max(0, word.StartSeconds - localStart);
                var end = segment.OutputStartSeconds + Math.Min(
                    segment.OutputEndSeconds - segment.OutputStartSeconds,
                    word.EndSeconds - localStart);
                if (end - start >= 0.035)
                {
                    mapped.Add(new RosyTranscriptWord(word.Text, start, end));
                }
                break;
            }
        }
        return mapped;
    }

    private static List<RosySilenceRange> SplitForFraming(
        IReadOnlyList<RosySilenceRange> ranges,
        IReadOnlyList<RosyTranscriptWord> words,
        double interval)
    {
        var output = new List<RosySilenceRange>();
        foreach (var range in ranges)
        {
            var cursor = range.StartSeconds;
            while (range.EndSeconds - cursor > interval + 1.5)
            {
                var target = cursor + interval;
                var boundary = words
                    .Where(word => word.EndSeconds > target - 1.3 && word.EndSeconds < target + 1.3)
                    .OrderBy(word => EndsSentence(word.Text) ? 0 : 1)
                    .ThenBy(word => Math.Abs(word.EndSeconds - target))
                    .Select(word => word.EndSeconds)
                    .FirstOrDefault(target);
                boundary = Math.Clamp(boundary, cursor + 2.0, range.EndSeconds - 1.0);
                output.Add(new RosySilenceRange(cursor, boundary));
                cursor = boundary;
            }
            if (range.EndSeconds - cursor > 0.05)
            {
                output.Add(new RosySilenceRange(cursor, range.EndSeconds));
            }
        }
        return output;
    }

    private static List<RosySilenceRange> MergeRanges(
        IEnumerable<RosySilenceRange> ranges, double start, double end)
    {
        var ordered = ranges
            .Select(range => new RosySilenceRange(
                Math.Clamp(range.StartSeconds, start, end), Math.Clamp(range.EndSeconds, start, end)))
            .Where(range => range.DurationSeconds > 0.03)
            .OrderBy(range => range.StartSeconds)
            .ToArray();
        var merged = new List<RosySilenceRange>();
        foreach (var range in ordered)
        {
            if (merged.Count == 0 || range.StartSeconds > merged[^1].EndSeconds + 0.04)
            {
                merged.Add(range);
            }
            else
            {
                merged[^1] = merged[^1] with
                {
                    EndSeconds = Math.Max(merged[^1].EndSeconds, range.EndSeconds)
                };
            }
        }
        return merged;
    }

    private static IEnumerable<RosySilenceRange> ComplementRanges(
        IReadOnlyList<RosySilenceRange> removals, double start, double end)
    {
        var cursor = start;
        foreach (var removal in removals)
        {
            if (removal.StartSeconds > cursor)
            {
                yield return new RosySilenceRange(cursor, removal.StartSeconds);
            }
            cursor = Math.Max(cursor, removal.EndSeconds);
        }
        if (cursor < end)
        {
            yield return new RosySilenceRange(cursor, end);
        }
    }

    private static bool EndsSentence(string value) =>
        value.EndsWith('.') || value.EndsWith('!') || value.EndsWith('?');

    private static string NormalizeWord(string value) =>
        Regex.Replace(value, @"[^\p{L}\p{N}$]", string.Empty).ToLowerInvariant();

    private static bool IsEmphasisWord(string value)
    {
        var normalized = NormalizeWord(value);
        return HookWords.Contains(normalized) || normalized.StartsWith('$') ||
               normalized.Any(char.IsDigit) ||
               (value.Length >= 3 && value.Any(char.IsLetter) &&
                value.All(character => !char.IsLetter(character) || char.IsUpper(character)));
    }
}

internal sealed class RosySubjectTracker(string ffmpegPath)
{
    private const int Width = 160;
    private const int Height = 90;
    private const int FramesPerSecond = 2;

    public async Task<IReadOnlyList<RosySubjectSample>> TrackAsync(
        string source,
        double startSeconds,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-ss", F(startSeconds), "-i", source,
                     "-t", F(durationSeconds), "-an", "-vf", $"fps={FramesPerSecond},scale={Width}:{Height},format=gray",
                     "-f", "rawvideo", "-pix_fmt", "gray", "-"
                 })
        {
            info.ArgumentList.Add(argument);
        }
        using var process = new Process { StartInfo = info };
        if (!process.Start())
        {
            return [];
        }
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        var frame = new byte[Width * Height];
        byte[]? previous = null;
        var samples = new List<RosySubjectSample>();
        var frameIndex = 0;
        var smoothed = 0.5;
        try
        {
            while (await ReadFrameAsync(
                       process.StandardOutput.BaseStream, frame, cancellationToken))
            {
                if (previous is null)
                {
                    previous = frame.ToArray();
                    samples.Add(new RosySubjectSample(0, 0.5, 0));
                    ++frameIndex;
                    continue;
                }
                double total = 0;
                double weightedX = 0;
                for (var y = 4; y < Height - 4; ++y)
                {
                    for (var x = 4; x < Width - 4; ++x)
                    {
                        var offset = y * Width + x;
                        var difference = Math.Abs(frame[offset] - previous[offset]);
                        if (difference < 10)
                        {
                            continue;
                        }
                        // Central vertical weighting avoids subtitles and edge transitions stealing focus.
                        var weight = difference * (0.65 + 0.35 * (1.0 - Math.Abs(y - Height / 2.0) / (Height / 2.0)));
                        total += weight;
                        weightedX += weight * x;
                    }
                }
                var confidence = Math.Clamp(total / (Width * Height * 18.0), 0, 1);
                var measured = total > Width * Height * 1.5 ? weightedX / total / Width : 0.5;
                measured = Math.Clamp(measured, 0.18, 0.82);
                smoothed = confidence > 0.05 ? smoothed * 0.72 + measured * 0.28 : smoothed;
                samples.Add(new RosySubjectSample(
                    frameIndex / (double)FramesPerSecond, smoothed, confidence));
                Buffer.BlockCopy(frame, 0, previous, 0, frame.Length);
                ++frameIndex;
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
        _ = await error;
        return process.ExitCode == 0 ? samples : [];
    }

    private static async Task<bool> ReadFrameAsync(
        Stream stream, byte[] frame, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < frame.Length)
        {
            var read = await stream.ReadAsync(frame.AsMemory(offset, frame.Length - offset), cancellationToken);
            if (read == 0)
            {
                return false;
            }
            offset += read;
        }
        return true;
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

internal sealed class RosySilenceDetector(string ffmpegPath)
{
    private static readonly Regex StartPattern = new(
        @"silence_start:\s*([0-9.]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EndPattern = new(
        @"silence_end:\s*([0-9.]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<RosySilenceRange>> DetectAsync(
        string source,
        double startSeconds,
        double durationSeconds,
        RosyPresetConfig config,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-ss", F(startSeconds), "-i", source,
                     "-t", F(durationSeconds), "-vn", "-af",
                     $"silencedetect=noise={F(config.SilenceThresholdDb)}dB:d={F(config.MinimumSilenceDuration)}",
                     "-f", "null", "-"
                 })
        {
            info.ArgumentList.Add(argument);
        }
        var result = await RunAsync(info, cancellationToken);
        if (result.ExitCode != 0)
        {
            return [];
        }
        return Parse(result.StandardError, durationSeconds);
    }

    internal static IReadOnlyList<RosySilenceRange> Parse(string diagnostic, double duration)
    {
        var ranges = new List<RosySilenceRange>();
        double? pending = null;
        foreach (var line in diagnostic.Split('\n'))
        {
            var start = StartPattern.Match(line);
            if (start.Success && double.TryParse(start.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var startValue))
            {
                pending = startValue;
            }
            var end = EndPattern.Match(line);
            if (pending.HasValue && end.Success && double.TryParse(end.Groups[1].Value,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var endValue))
            {
                ranges.Add(new RosySilenceRange(pending.Value, Math.Min(duration, endValue)));
                pending = null;
            }
        }
        if (pending.HasValue)
        {
            ranges.Add(new RosySilenceRange(pending.Value, duration));
        }
        return ranges;
    }

    private static async Task<(int ExitCode, string StandardError)> RunAsync(
        ProcessStartInfo info, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = info };
        if (!process.Start())
        {
            return (-1, string.Empty);
        }
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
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
        return (process.ExitCode, await error);
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

internal sealed class RosyRenderer(string ffmpegPath)
{
    public async Task<string> RenderAsync(
        string source,
        RosyEditPlan plan,
        string outputPath,
        string? captionPath,
        string? titlePath,
        bool hasAudio,
        CancellationToken cancellationToken)
    {
        if (plan.Segments.Count == 0)
        {
            throw new BackendUnavailableException("rosy_empty_edit_plan", "Rosy found no usable video after editing.");
        }
        var filter = BuildFilter(plan, captionPath, titlePath, hasAudio);
        var gpu = await TryRenderAsync(source, plan, outputPath, filter, hasAudio, true, cancellationToken);
        if (gpu)
        {
            return "NVENC";
        }
        File.Delete(outputPath);
        if (!await TryRenderAsync(source, plan, outputPath, filter, hasAudio, false, cancellationToken))
        {
            throw new BackendUnavailableException(
                "rosy_render_failed", "Rosy could not render this edit plan with NVENC or libx264.");
        }
        return "libx264";
    }

    internal static string BuildFilter(
        RosyEditPlan plan, string? captionPath, string? titlePath, bool hasAudio)
    {
        var builder = new StringBuilder();
        var count = plan.Segments.Count;
        if (count > 1)
        {
            builder.Append("[0:v]split=").Append(count);
            for (var index = 0; index < count; ++index)
            {
                builder.Append("[vsrc").Append(index).Append(']');
            }
            builder.Append(';');
            if (hasAudio)
            {
                builder.Append("[0:a]asplit=").Append(count);
                for (var index = 0; index < count; ++index)
                {
                    builder.Append("[asrc").Append(index).Append(']');
                }
                builder.Append(';');
            }
        }
        var inputOffset = plan.SourceStartSeconds;
        for (var index = 0; index < count; ++index)
        {
            var segment = plan.Segments[index];
            var localStart = Math.Max(0, segment.SourceStartSeconds - inputOffset);
            var localEnd = Math.Max(localStart + 0.04, segment.SourceEndSeconds - inputOffset);
            var zoomWidth = Even(1080 * segment.ZoomScale);
            var zoomHeight = Even(1920 * segment.ZoomScale);
            var inputLabel = count > 1 ? $"[vsrc{index}]" : "[0:v]";
            if (segment.FramingMode is "Balanced" or "Fit with Background")
            {
                builder.Append(inputLabel)
                    .Append("trim=start=").Append(F(localStart)).Append(":end=").Append(F(localEnd))
                    .Append(",setpts=PTS-STARTPTS,split=2[bgsrc").Append(index)
                    .Append("][fgsrc").Append(index).Append("];")
                    .Append("[bgsrc").Append(index)
                    .Append("]scale=1080:1920:force_original_aspect_ratio=increase,")
                    .Append("crop=1080:1920,boxblur=24:2,eq=brightness=-0.16:saturation=0.72")
                    .Append("[bg").Append(index).Append("];")
                    .Append("[fgsrc").Append(index).Append("]scale=").Append(zoomWidth).Append(':')
                    .Append(zoomHeight).Append(":force_original_aspect_ratio=decrease,setsar=1")
                    .Append("[fg").Append(index).Append("];")
                    .Append("[bg").Append(index).Append("][fg").Append(index)
                    .Append("]overlay=x='if(lte(w,W),(W-w)/2,max(W-w,min(0,W/2-w*")
                    .Append(F(segment.SubjectCenterX)).Append(")))':y='(H-h)/2',setsar=1")
                    .Append("[v").Append(index).Append("];");
            }
            else
            {
                builder.Append(inputLabel)
                    .Append("trim=start=").Append(F(localStart)).Append(":end=").Append(F(localEnd))
                    .Append(",setpts=PTS-STARTPTS,scale=").Append(zoomWidth).Append(':').Append(zoomHeight)
                    .Append(":force_original_aspect_ratio=increase,crop=1080:1920:x='max(0,min(iw-1080,iw*")
                    .Append(F(segment.SubjectCenterX)).Append("-540))':y='max(0,(ih-1920)/2)',setsar=1")
                    .Append("[v").Append(index).Append("];");
            }
            if (hasAudio)
            {
                builder.Append(count > 1 ? $"[asrc{index}]" : "[0:a]")
                    .Append("atrim=start=").Append(F(localStart)).Append(":end=").Append(F(localEnd))
                    .Append(",asetpts=PTS-STARTPTS[a").Append(index).Append("];");
            }
        }
        for (var index = 0; index < count; ++index)
        {
            builder.Append("[v").Append(index).Append(']');
            if (hasAudio)
            {
                builder.Append("[a").Append(index).Append(']');
            }
        }
        builder.Append("concat=n=").Append(count).Append(":v=1:a=").Append(hasAudio ? 1 : 0);
        if (hasAudio)
        {
            builder.Append("[vbase][aout]");
        }
        else
        {
            builder.Append("[vbase]");
        }
        builder.Append(';').Append("[vbase]");
        if (!string.IsNullOrWhiteSpace(titlePath))
        {
            builder.Append("drawbox=x=54:y=70:w=972:h=230:color=white@0.96:t=fill,")
                .Append("drawtext=font='DejaVu Sans':textfile='")
                .Append(RosyCoordinator.EscapeFilterPath(titlePath))
                .Append("':expansion=none:fontcolor=black:fontsize=54:line_spacing=8:")
                .Append("x=(w-text_w)/2:y=100+(170-text_h)/2:fix_bounds=true,");
        }
        if (!string.IsNullOrWhiteSpace(captionPath))
        {
            builder.Append("ass='").Append(RosyCoordinator.EscapeFilterPath(captionPath)).Append("'");
        }
        else
        {
            builder.Append("null");
        }
        builder.Append("[vout]");
        return builder.ToString();
    }

    private async Task<bool> TryRenderAsync(
        string source,
        RosyEditPlan plan,
        string outputPath,
        string filter,
        bool hasAudio,
        bool nvenc,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error" })
        {
            info.ArgumentList.Add(argument);
        }
        if (nvenc)
        {
            info.ArgumentList.Add("-hwaccel");
            info.ArgumentList.Add("cuda");
        }
        foreach (var argument in new[]
                 {
                     "-ss", F(plan.SourceStartSeconds), "-i", source,
                     "-filter_complex", filter, "-map", "[vout]"
                 })
        {
            info.ArgumentList.Add(argument);
        }
        if (hasAudio)
        {
            info.ArgumentList.Add("-map");
            info.ArgumentList.Add("[aout]");
        }
        foreach (var argument in nvenc
                     ? new[] { "-c:v", "h264_nvenc", "-preset", "p3", "-cq", "21", "-b:v", "0" }
                     : new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "20" })
        {
            info.ArgumentList.Add(argument);
        }
        if (hasAudio)
        {
            info.ArgumentList.Add("-c:a");
            info.ArgumentList.Add("aac");
            info.ArgumentList.Add("-b:a");
            info.ArgumentList.Add("160k");
        }
        foreach (var argument in new[] { "-movflags", "+faststart", "-y", outputPath })
        {
            info.ArgumentList.Add(argument);
        }
        using var process = new Process { StartInfo = info };
        if (!process.Start())
        {
            return false;
        }
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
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
        _ = await output;
        _ = await error;
        return process.ExitCode == 0 && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
    }

    private static int Even(double value)
    {
        var rounded = Math.Max(2, (int)Math.Round(value));
        return rounded % 2 == 0 ? rounded : rounded + 1;
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

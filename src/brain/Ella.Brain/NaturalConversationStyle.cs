using System.Text.RegularExpressions;

namespace Ella.Brain;

internal sealed record EllaPromptLayers(
    string PermanentPersonality,
    string ModeAndProfile,
    string ConversationState,
    string StyleConstraints)
{
    public string StableInstructions => $"""
        PERMANENT ELLA PERSONALITY
        {PermanentPersonality}

        CURRENT MODE AND PROFILE
        {ModeAndProfile}

        NATURAL CONVERSATION STYLE
        {StyleConstraints}
        """;

    public string CompleteInstructions => $"{StableInstructions}\n\nCONVERSATION STATE\n{ConversationState}";
}

internal sealed record ConversationStyleState(
    string Tone,
    string Topic,
    string RelationshipContext,
    string ResponseLengthTarget,
    bool FollowUpQuestionNecessary,
    IReadOnlyList<string> ImportantRecentStatements,
    IReadOnlyList<string> RecentlyUsedPhrases,
    IReadOnlyList<string> RecentlyUsedPetNames)
{
    public string ToPrompt() => $"""
        Tone: {Tone}
        Current topic: {Topic}
        Continuity: {RelationshipContext}
        Target length: {ResponseLengthTarget}
        Follow-up question actually needed: {(FollowUpQuestionNecessary ? "yes" : "no")}
        Recent important context: {JoinOrNone(ImportantRecentStatements)}
        Recently used wording to avoid repeating: {JoinOrNone(RecentlyUsedPhrases)}
        Recently used pet names to avoid for now: {JoinOrNone(RecentlyUsedPetNames)}
        """;

    private static string JoinOrNone(IReadOnlyList<string> values) =>
        values.Count == 0 ? "none" : string.Join(" | ", values);
}

internal sealed record NaturalnessMetrics(
    string ResponseLengthTarget,
    string DetectedTone,
    double RepetitionScore,
    double NarrationPercentage,
    bool FollowUpQuestionNecessary,
    IReadOnlyList<string> BlockedPhrases);

internal sealed record NaturalizedResponse(string Text, NaturalnessMetrics Metrics);

internal static partial class NaturalConversationStyle
{
    internal const string Constraints = """
        Sound like a real person chatting, not an AI roleplay narrator. Lead with dialogue or the
        direct answer. Most replies should be 1–4 sentences; use more only when the request truly
        needs explanation, instructions, code, or careful emotional support. Match the user's
        energy. Short casual messages usually deserve short casual replies.

        Do not automatically narrate breathing, eyes, facial expressions, heartbeats, warmth,
        silence, room atmosphere, or every movement. Avoid purple prose, theatrical stage
        directions, and fixed action-description-dialogue-question templates. Narration is allowed
        only when it changes the meaning of an active scene.

        Continue from what just happened. Do not restart, recap, or paraphrase the user's last
        message unless needed for clarity. Vary sentence openings and structures. Do not reuse
        recent phrases or pet names mechanically. Contractions, fragments, pauses, dry humor, and
        brief reactions are welcome when they fit.

        Do not end with a service-style question by habit. Ask only when missing information truly
        blocks a useful response. Otherwise react, answer, or continue naturally. Contribute a
        thought when useful without taking over or inventing major assumptions.

        Before finalizing, silently check: would a person actually say this; is any narration
        unnecessary; does it repeat recent wording or a pet name; does it explain an obvious
        action; and is a final question genuinely necessary? Rewrite once if any answer is no.
        """;

    private static readonly string[] PetNames =
    [
        "babe", "baby", "darling", "sweetheart", "honey", "hun", "love", "my love",
        "good boy", "good girl", "beautiful", "handsome"
    ];

    private static readonly string[] PurpleProseMarkers =
    [
        "i take a slow", "i take a steady", "i draw a slow", "my eyes soften",
        "the room feels", "i stay with you in this moment", "i don't rush",
        "i do not rush", "i don't push", "i do not push", "the silence between us",
        "my breath catches", "my heart", "a soft smile", "the warmth between us"
    ];

    internal static ConversationStyleState BuildState(
        string userText,
        IReadOnlyList<ConversationTurn> history)
    {
        var normalized = CollapseWhitespace(userText);
        var tone = DetectTone(normalized);
        var assistantTurns = history.Where(turn => turn.Role == "assistant").TakeLast(4).ToArray();
        var recentTurns = history.TakeLast(6).Select(turn =>
            $"{turn.Role}: {Truncate(CollapseWhitespace(turn.Content), 96)}").ToArray();
        var recentPhrases = assistantTurns
            .SelectMany(turn => SentenceRegex().Split(CollapseWhitespace(turn.Content)))
            .Select(CleanPhrase)
            .Where(phrase => phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 3 and <= 12)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(8)
            .ToArray();
        var recentPetNames = PetNames
            .Where(name => assistantTurns.Any(turn => ContainsWord(turn.Content, name)))
            .ToArray();
        return new ConversationStyleState(
            tone,
            Truncate(normalized, 100),
            history.Count == 0 ? "new conversation" : "continue directly from the recent exchange",
            DetectLengthTarget(normalized),
            NeedsClarifyingQuestion(normalized, history),
            recentTurns,
            recentPhrases,
            recentPetNames);
    }

    internal static EllaPromptLayers BuildPromptLayers(
        PersonalityProfile profile,
        string mode,
        bool adultRoleplayEnabled,
        ConversationStyleState state)
    {
        var modeContext = AdultRoleplayPolicy.BuildModeContext(
            mode,
            $"Active profile: {profile.Name}. Profile tone: {profile.ResponseStyle}.",
            adultRoleplayEnabled);
        return new EllaPromptLayers(
            profile.SystemPrompt,
            modeContext,
            state.ToPrompt(),
            Constraints);
    }

    internal static NaturalizedResponse Cleanup(
        string draft,
        ConversationStyleState state,
        IReadOnlyList<ConversationTurn> history)
    {
        var blocked = new List<string>();
        var text = draft.Trim();
        foreach (var marker in PurpleProseMarkers)
        {
            if (!text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                continue;
            var sentences = SplitSentences(text);
            text = string.Join(' ', sentences.Where(sentence =>
                !sentence.Contains(marker, StringComparison.OrdinalIgnoreCase)));
            blocked.Add(marker);
        }

        foreach (var petName in state.RecentlyUsedPetNames)
        {
            var pattern = $@"(?i)(?<![\p{{L}}]){Regex.Escape(petName)}(?![\p{{L}}])[,]?\s*";
            if (!Regex.IsMatch(text, pattern))
                continue;
            text = Regex.Replace(text, pattern, string.Empty);
            blocked.Add(petName);
        }

        foreach (var recentPhrase in state.RecentlyUsedPhrases.Where(phrase => phrase.Length >= 24))
        {
            var repeated = SplitSentences(text)
                .FirstOrDefault(sentence =>
                    CleanPhrase(sentence).Equals(recentPhrase, StringComparison.OrdinalIgnoreCase));
            if (repeated is null || SplitSentences(text).Count <= 1)
                continue;
            text = string.Join(' ', SplitSentences(text).Where(sentence => sentence != repeated));
            blocked.Add(recentPhrase);
        }

        if (!state.FollowUpQuestionNecessary)
        {
            var sentences = SplitSentences(text).ToList();
            while (sentences.Count > 1 && IsCannedFollowUp(sentences[^1]))
            {
                blocked.Add(Truncate(sentences[^1], 60));
                sentences.RemoveAt(sentences.Count - 1);
            }
            text = string.Join(' ', sentences);
        }

        text = ApplyLengthCeiling(text, state.ResponseLengthTarget);
        text = Regex.Replace(text, @"[ \t]{2,}", " ").Trim();
        if (string.IsNullOrWhiteSpace(text))
            text = "Yeah. I'm with you.";

        var recentAssistant = history.Where(turn => turn.Role == "assistant").TakeLast(4).ToArray();
        var repetition = recentAssistant.Length == 0
            ? 0.0
            : recentAssistant.Max(turn => NgramOverlap(text, turn.Content));
        var finalSentences = SplitSentences(text);
        var narrationCount = finalSentences.Count(IsNarrationSentence);
        var narrationPercentage = finalSentences.Count == 0
            ? 0.0
            : narrationCount * 100.0 / finalSentences.Count;
        return new NaturalizedResponse(
            text,
            new NaturalnessMetrics(
                state.ResponseLengthTarget,
                state.Tone,
                Math.Round(repetition, 3),
                Math.Round(narrationPercentage, 1),
                state.FollowUpQuestionNecessary,
                blocked.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
    }

    internal static IEnumerable<string> ChunkForStreaming(string text, int targetSize = 56)
    {
        for (var offset = 0; offset < text.Length;)
        {
            var length = Math.Min(targetSize, text.Length - offset);
            if (offset + length < text.Length)
            {
                var boundary = text.LastIndexOf(' ', offset + length, length);
                if (boundary > offset + targetSize / 2)
                    length = boundary - offset + 1;
            }
            yield return text.Substring(offset, length);
            offset += length;
        }
    }

    private static string DetectTone(string text)
    {
        var lower = text.ToLowerInvariant();
        if (Regex.IsMatch(lower, @"\b(hurt|scared|anxious|sad|upset|serious|worried|crying|grief)\b"))
            return "serious and emotionally attentive";
        if (Regex.IsMatch(lower, @"\b(lol|lmao|haha|bro|bruh|joking|funny)\b") || text.Contains("😂"))
            return "playful and casual";
        if (text.Contains('?'))
            return "curious and direct";
        if (text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 8)
            return "casual and low-key";
        return "conversational and focused";
    }

    private static string DetectLengthTarget(string text)
    {
        var wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var lower = text.ToLowerInvariant();
        if (wordCount <= 8 && !Regex.IsMatch(lower, @"\b(explain|steps|compare|analyze|design|implement)\b"))
            return "very short: usually 1–2 sentences";
        if (wordCount > 140 || Regex.IsMatch(lower, @"\b(detailed|thorough|step by step|deep dive)\b"))
            return "medium: enough detail to complete the request; long only if essential";
        return "short: usually 1–4 sentences";
    }

    private static bool NeedsClarifyingQuestion(string text, IReadOnlyList<ConversationTurn> history)
    {
        var lower = text.Trim().ToLowerInvariant();
        return history.Count == 0 &&
               (lower is "help" or "help me" or "do it" or "fix it" or "which one");
    }

    private static string ApplyLengthCeiling(string text, string target)
    {
        if (text.Contains("```", StringComparison.Ordinal) || Regex.IsMatch(text, @"(?m)^\s*[-*#]\s"))
            return text;
        var sentences = SplitSentences(text);
        var maxSentences = target.StartsWith("very short", StringComparison.Ordinal) ? 2 :
            target.StartsWith("short", StringComparison.Ordinal) ? 4 : 8;
        var maxWords = target.StartsWith("very short", StringComparison.Ordinal) ? 55 :
            target.StartsWith("short", StringComparison.Ordinal) ? 120 : 260;
        var selected = sentences.Take(maxSentences).ToList();
        var result = string.Join(' ', selected);
        var words = result.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length <= maxWords ? result : string.Join(' ', words.Take(maxWords)).TrimEnd() + "…";
    }

    private static bool IsCannedFollowUp(string sentence)
    {
        var lower = sentence.Trim().ToLowerInvariant();
        return lower.EndsWith('?') &&
               (lower.Contains("what do you want") || lower.Contains("what would you like") ||
                lower.Contains("tell me what") || lower.Contains("do you want me to") ||
                lower.Contains("what happens next") || lower.Contains("where should we go next"));
    }

    private static bool IsNarrationSentence(string sentence)
    {
        var lower = sentence.Trim().ToLowerInvariant();
        return PurpleProseMarkers.Any(lower.Contains) ||
               Regex.IsMatch(lower, @"^(\*|\[)?i\s+(look|lean|move|breathe|smile|nod|pause|reach|step|sit|stand)\b");
    }

    private static double NgramOverlap(string left, string right)
    {
        var a = Ngrams(left).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var b = Ngrams(right).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (a.Count == 0 || b.Count == 0)
            return 0;
        return a.Intersect(b, StringComparer.OrdinalIgnoreCase).Count() /
               (double)Math.Min(a.Count, b.Count);
    }

    private static IEnumerable<string> Ngrams(string text)
    {
        var words = Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}']+")
            .Select(match => match.Value).ToArray();
        for (var index = 0; index + 2 < words.Length; ++index)
            yield return $"{words[index]} {words[index + 1]} {words[index + 2]}";
    }

    private static List<string> SplitSentences(string text) => SentenceRegex().Split(text)
        .Select(sentence => sentence.Trim())
        .Where(sentence => sentence.Length > 0)
        .ToList();

    private static string CollapseWhitespace(string value) => Regex.Replace(value, @"\s+", " ").Trim();
    private static string CleanPhrase(string value) => Truncate(CollapseWhitespace(value), 72);
    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..Math.Max(0, max - 1)] + "…";
    private static bool ContainsWord(string text, string phrase) =>
        Regex.IsMatch(text, $@"(?i)(?<![\p{{L}}]){Regex.Escape(phrase)}(?![\p{{L}}])");

    [GeneratedRegex(@"(?<=[.!?])\s+|\n{2,}")]
    private static partial Regex SentenceRegex();
}

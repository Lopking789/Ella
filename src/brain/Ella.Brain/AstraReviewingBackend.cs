using System.Runtime.CompilerServices;
using System.Text;

namespace Ella.Brain;

internal sealed class AstraReviewingBackend : IBrainBackend
{
    private readonly IBrainBackend _sol;
    private readonly IBrainBackend _astra;
    private readonly int _maxRevisionCycles;

    public AstraReviewingBackend(
        IBrainBackend sol,
        IBrainBackend astra,
        int maxRevisionCycles = 3)
    {
        _sol = sol;
        _astra = astra;
        _maxRevisionCycles = Math.Clamp(maxRevisionCycles, 1, 8);
    }

    public string Id => "sol-astra-review-pipeline";
    public string DisplayName => "GPT-5.6 Sol + GPT-6 Astra review";

    public async IAsyncEnumerable<string> StreamResponseAsync(
        BrainRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var draft = await CollectAsync(_sol.StreamResponseAsync(request, cancellationToken),
            cancellationToken);

        for (var cycle = 1; cycle <= _maxRevisionCycles; ++cycle)
        {
            var reviewPrompt = BuildReviewPrompt(request.Text, draft);
            var reviewRequest = request with
            {
                Text = reviewPrompt,
                ConversationId = $"{request.ConversationId}:astra-review",
                MessageId = $"{request.MessageId}:review:{cycle}"
            };
            var reviewText = await CollectAsync(
                _astra.StreamResponseAsync(reviewRequest, cancellationToken), cancellationToken);
            var review = ParseReview(reviewText);
            if (review.Passed)
            {
                foreach (var chunk in Chunk(draft))
                {
                    yield return chunk;
                }
                yield break;
            }

            var revisionPrompt = BuildRevisionPrompt(request.Text, draft, review.Instructions);
            var revisionRequest = request with
            {
                Text = revisionPrompt,
                MessageId = $"{request.MessageId}:revision:{cycle}"
            };
            draft = await CollectAsync(
                _sol.StreamResponseAsync(revisionRequest, cancellationToken), cancellationToken);
        }

        foreach (var chunk in Chunk(draft))
        {
            yield return chunk;
        }
    }

    internal static ReviewDecision ParseReview(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Equals("PASS", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("PASS\n", StringComparison.OrdinalIgnoreCase))
        {
            return new ReviewDecision(true, string.Empty);
        }

        const string revise = "REVISE";
        if (trimmed.StartsWith(revise, StringComparison.OrdinalIgnoreCase))
        {
            var instructions = trimmed[revise.Length..].TrimStart(':', '-', ' ', '\r', '\n');
            return new ReviewDecision(false,
                string.IsNullOrWhiteSpace(instructions)
                    ? "Correct the draft's substantive issues and return a complete final answer."
                    : instructions);
        }

        return new ReviewDecision(false, trimmed);
    }

    private static string BuildReviewPrompt(string userRequest, string draft) => $$"""
        You are GPT-6 Astra acting only as Ella's reviewer. Evaluate the Sol draft for factual
        correctness, completeness, safety, internal consistency, and whether it satisfies the
        request. Do not rewrite the answer. Return exactly `PASS` when no material revision is
        needed. Otherwise return `REVISE:` followed by concise, actionable instructions.

        USER REQUEST:
        {{userRequest}}

        SOL DRAFT:
        {{draft}}
        """;

    private static string BuildRevisionPrompt(
        string userRequest,
        string draft,
        string instructions) => $$"""
        Produce a corrected final answer to the original request. Apply every reviewer instruction.
        Return only the complete revised answer, without discussing the review loop.

        ORIGINAL REQUEST:
        {{userRequest}}

        PREVIOUS DRAFT:
        {{draft}}

        ASTRA REVISION INSTRUCTIONS:
        {{instructions}}
        """;

    private static async Task<string> CollectAsync(
        IAsyncEnumerable<string> source,
        CancellationToken cancellationToken)
    {
        var result = new StringBuilder();
        await foreach (var chunk in source.WithCancellation(cancellationToken))
        {
            result.Append(chunk);
        }
        return result.ToString();
    }

    private static IEnumerable<string> Chunk(string text)
    {
        const int chunkSize = 48;
        for (var offset = 0; offset < text.Length; offset += chunkSize)
        {
            yield return text.Substring(offset, Math.Min(chunkSize, text.Length - offset));
        }
    }

    public ValueTask DisposeAsync() => _astra.DisposeAsync();
}

internal sealed record ReviewDecision(bool Passed, string Instructions);

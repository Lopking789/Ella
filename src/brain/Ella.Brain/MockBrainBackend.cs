using System.Runtime.CompilerServices;

namespace Ella.Brain;

internal sealed class MockBrainBackend : IBrainBackend
{
    public string Id => "mock-stream-v1";
    public string DisplayName => "Mock Stream";

    public async IAsyncEnumerable<string> StreamResponseAsync(
        BrainRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var response = $"Ella's native process link is confirmed. Ella received: “{request.Text}” " +
                       $"The active display mode is {request.Mode}. This response is streaming " +
                       "from the C# brain over Ella's structured local Unix socket.";

        var words = response.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < words.Length; ++index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(35, cancellationToken);
            yield return index + 1 == words.Length ? words[index] : words[index] + " ";
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

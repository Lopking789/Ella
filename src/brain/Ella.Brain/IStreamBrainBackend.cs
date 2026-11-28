namespace Ella.Brain;

internal interface IBrainBackend : IAsyncDisposable
{
    string Id { get; }
    string DisplayName { get; }
    IAsyncEnumerable<string> StreamResponseAsync(
        BrainRequest request,
        CancellationToken cancellationToken);
}

internal interface ICloudBrain : IBrainBackend
{
}

namespace Ella.Brain;

internal sealed class BrainRouter : IAsyncDisposable
{
    private readonly IBrainBackend _mock;
    private readonly ICloudBrain? _cloud;
    private readonly IBrainBackend? _reviewedCloud;
    private readonly IBrainBackend? _local;
    private readonly bool _forceMock;

    public BrainRouter(
        IBrainBackend mock,
        ICloudBrain? cloud,
        IBrainBackend? reviewedCloud,
        IBrainBackend? local,
        bool forceMock)
    {
        _mock = mock;
        _cloud = cloud;
        _reviewedCloud = reviewedCloud;
        _local = local;
        _forceMock = forceMock;
    }

    public IBrainBackend Resolve(string mode)
    {
        if (_forceMock)
        {
            return _mock;
        }

        return mode switch
        {
            "SOL" when _cloud is not null => _cloud,
            "SOL" => throw new BackendUnavailableException(
                "cloud_backend_unavailable",
                "The supported Codex/ChatGPT bridge is not available on this system."),
            "SOL + ASTRA" when _reviewedCloud is not null => _reviewedCloud,
            "SOL + ASTRA" => throw new BackendUnavailableException(
                "review_pipeline_unavailable",
                "The Astra review pipeline is unavailable because the Codex backend is not configured."),
            "LOCAL" when _local is not null => _local,
            "LOCAL" => throw new BackendUnavailableException(
                "local_backend_unavailable",
                "Configure a loopback llama.cpp server or select a compatible GGUF model."),
            AdultRoleplayPolicy.Mode when _local is not null => _local,
            AdultRoleplayPolicy.Mode => throw new BackendUnavailableException(
                "local_backend_unavailable",
                "Configure a loopback llama.cpp server or select a compatible GGUF model."),
            _ => throw new BackendUnavailableException(
                "invalid_brain_mode",
                $"Unknown Ella brain mode: {mode}")
        };
    }

    public object Describe() => new
    {
        defaultMode = _forceMock ? "MOCK" : "SOL",
        sol = _forceMock ? _mock.Id : _cloud?.Id,
        solWithAstra = _forceMock ? _mock.Id : _reviewedCloud?.Id,
        local = _forceMock ? _mock.Id : _local?.Id,
        adultRoleplay = _forceMock ? _mock.Id : _local?.Id,
        adultRoleplayLocalOnly = true,
        testMode = _forceMock
    };

    public async ValueTask DisposeAsync()
    {
        await _mock.DisposeAsync();
        if (_reviewedCloud is not null)
        {
            await _reviewedCloud.DisposeAsync();
        }
        if (_cloud is not null && !ReferenceEquals(_cloud, _mock))
        {
            await _cloud.DisposeAsync();
        }
        if (_local is not null)
        {
            await _local.DisposeAsync();
        }
    }
}

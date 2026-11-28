using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace Ella.Brain;

internal sealed class CodexAppServerClient : IAsyncDisposable
{
    private readonly string _codexPath;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Channel<JsonElement> _notifications = Channel.CreateUnbounded<JsonElement>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private Process? _process;
    private Task? _readerTask;
    private Task? _stderrTask;
    private long _nextRequestId;
    private bool _started;

    public CodexAppServerClient(string codexPath)
    {
        _codexPath = codexPath;
    }

    public ChannelReader<JsonElement> Notifications => _notifications.Reader;

    public async Task StartAsync(string requiredModel, CancellationToken cancellationToken)
    {
        if (_started)
        {
            return;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _codexPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("app-server");
        startInfo.ArgumentList.Add("--stdio");

        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the installed Codex app-server.");
        _readerTask = ReadLoopAsync(_lifetime.Token);
        _stderrTask = DrainStandardErrorAsync(_lifetime.Token);

        using var startupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startupTimeout.CancelAfter(TimeSpan.FromSeconds(15));

        await SendRequestAsync("initialize", new
        {
            clientInfo = new { name = "ella", title = "Ella", version = "0.2.0" },
            capabilities = new { experimentalApi = true }
        }, startupTimeout.Token);
        await SendNotificationAsync("initialized", new { }, startupTimeout.Token);

        var models = await SendRequestAsync("model/list", new { limit = 100 }, startupTimeout.Token);
        var solAvailable = models.TryGetProperty("data", out var modelData) &&
                           modelData.EnumerateArray().Any(model =>
                               model.TryGetProperty("model", out var modelName) &&
                               modelName.GetString() == requiredModel);
        if (!solAvailable)
        {
            throw new BackendUnavailableException(
                "sol_model_unavailable",
                $"The authenticated Codex installation does not offer {requiredModel}.");
        }
        _started = true;
    }

    public async Task<JsonElement> SendRequestAsync(
        string method,
        object parameters,
        CancellationToken cancellationToken)
    {
        EnsureRunning();
        var id = Interlocked.Increment(ref _nextRequestId);
        var completion = new TaskCompletionSource<JsonElement>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion))
        {
            throw new InvalidOperationException("Duplicate Codex app-server request identifier.");
        }

        try
        {
            await WriteAsync(new { id, method, @params = parameters }, cancellationToken);
            return await completion.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public Task SendNotificationAsync(
        string method,
        object parameters,
        CancellationToken cancellationToken) =>
        WriteAsync(new { method, @params = parameters }, cancellationToken);

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _process is not null)
            {
                var line = await _process.StandardOutput.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                using var document = JsonDocument.Parse(line);
                var message = document.RootElement.Clone();
                if (message.TryGetProperty("method", out _))
                {
                    if (message.TryGetProperty("id", out var serverRequestId))
                    {
                        await RejectServerRequestAsync(serverRequestId, cancellationToken);
                    }
                    else
                    {
                        await _notifications.Writer.WriteAsync(message, cancellationToken);
                    }
                    continue;
                }

                if (!message.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.Number ||
                    !_pending.TryGetValue(idElement.GetInt64(), out var pending))
                {
                    continue;
                }

                if (message.TryGetProperty("error", out var error))
                {
                    var errorMessage = error.TryGetProperty("message", out var detail)
                        ? detail.GetString()
                        : "Unknown Codex app-server error.";
                    pending.TrySetException(new InvalidOperationException(errorMessage));
                }
                else if (message.TryGetProperty("result", out var result))
                {
                    pending.TrySetResult(result.Clone());
                }
            }

            FailPending("The Codex app-server closed its output stream.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            FailPending("The Codex app-server was stopped.");
        }
        catch (Exception exception)
        {
            _notifications.Writer.TryComplete(exception);
            foreach (var pending in _pending.Values)
            {
                pending.TrySetException(exception);
            }
        }
        finally
        {
            _notifications.Writer.TryComplete();
        }
    }

    private async Task RejectServerRequestAsync(JsonElement id, CancellationToken cancellationToken)
    {
        object responseId = id.ValueKind == JsonValueKind.String
            ? id.GetString() ?? string.Empty
            : id.GetInt64();
        await WriteAsync(new
        {
            id = responseId,
            error = new
            {
                code = -32001,
                message = "Ella conversation mode does not authorize Codex tool or permission requests."
            }
        }, cancellationToken);
    }

    private async Task DrainStandardErrorAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _process is not null &&
                   await _process.StandardError.ReadLineAsync(cancellationToken) is not null)
            {
                // Intentionally drained but never forwarded: provider diagnostics may contain
                // sensitive request context and do not form part of the structured protocol.
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task WriteAsync(object message, CancellationToken cancellationToken)
    {
        EnsureRunning();
        var json = JsonSerializer.Serialize(message, Protocol.JsonOptions);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await _process!.StandardInput.WriteLineAsync(json.AsMemory(), cancellationToken);
            await _process.StandardInput.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void EnsureRunning()
    {
        if (_process is null || _process.HasExited)
        {
            throw new BackendUnavailableException(
                "codex_app_server_unavailable",
                "The installed Codex app-server is not running.");
        }
    }

    private void FailPending(string message)
    {
        var exception = new BackendUnavailableException("codex_app_server_closed", message);
        foreach (var pending in _pending.Values)
        {
            pending.TrySetException(exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        if (_process is not null && !_process.HasExited)
        {
            try
            {
                _process.StandardInput.Close();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }
        }

        if (_readerTask is not null)
        {
            await _readerTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        if (_stderrTask is not null)
        {
            await _stderrTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _process?.Dispose();
        _writeLock.Dispose();
        _lifetime.Dispose();
    }
}

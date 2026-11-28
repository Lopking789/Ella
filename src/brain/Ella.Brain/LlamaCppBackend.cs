using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Ella.Brain;

internal sealed class LlamaCppBackend : IBrainBackend
{
    private const string DefaultSystemPrompt =
        "You are Ella, a private local desktop AI assistant. Be helpful, warm, clear, and honest. " +
        "All content in this conversation must remain on this computer.";

    private readonly HttpClient _httpClient;
    private readonly Uri? _configuredEndpoint;
    private readonly string? _serverExecutable;
    private readonly string? _modelPath;
    private readonly string _systemPrompt;
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private Process? _serverProcess;
    private Uri? _endpoint;
    private readonly Queue<string> _serverDiagnostics = new();

    internal LlamaCppBackend(
        Uri? endpoint,
        string? serverExecutable,
        string? modelPath,
        string? systemPrompt = null,
        HttpMessageHandler? handler = null)
    {
        _configuredEndpoint = endpoint;
        _serverExecutable = serverExecutable;
        _modelPath = modelPath;
        _systemPrompt = string.IsNullOrWhiteSpace(systemPrompt) ? DefaultSystemPrompt : systemPrompt;
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
    }

    public string Id => "llama.cpp-local";
    public string DisplayName => _modelPath is null ? "LOCAL • llama.cpp" :
        $"LOCAL • {Path.GetFileNameWithoutExtension(_modelPath)}";

    public static LlamaCppBackend? TryCreateFromEnvironment()
    {
        var systemPrompt = Environment.GetEnvironmentVariable("ELLA_LOCAL_SYSTEM_PROMPT");
        var endpointText = Environment.GetEnvironmentVariable("ELLA_LLAMA_ENDPOINT");
        if (!string.IsNullOrWhiteSpace(endpointText))
        {
            var endpoint = ValidateLoopbackEndpoint(endpointText);
            return new LlamaCppBackend(endpoint, null, null, systemPrompt);
        }

        var modelPath = Environment.GetEnvironmentVariable("ELLA_LOCAL_MODEL");
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            var modelDirectory = Path.Combine(Environment.CurrentDirectory, "models");
            if (Directory.Exists(modelDirectory))
            {
                var models = Directory.GetFiles(modelDirectory, "*.gguf", SearchOption.TopDirectoryOnly);
                if (models.Length == 1)
                {
                    modelPath = models[0];
                }
            }
        }

        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath) ||
            !Path.GetExtension(modelPath).Equals(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var serverPath = FindExecutable(
            Environment.GetEnvironmentVariable("ELLA_LLAMA_SERVER"),
            ["llama-server"]);
        return serverPath is null
            ? null
            : new LlamaCppBackend(null, serverPath, Path.GetFullPath(modelPath), systemPrompt);
    }

    public async IAsyncEnumerable<string> StreamResponseAsync(
        BrainRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await _turnLock.WaitAsync(cancellationToken);
        try
        {
            DiagnosticLog.Write("llama.request", "Prompt received by local backend", new
            {
                request.MessageId,
                request.ConversationId,
                request.Text
            });
            var endpoint = await EnsureServerAsync(cancellationToken);
            var history = request.History?.Select(message =>
                new LocalMessage(message.Role, message.Content)).ToList() ?? [];

            var systemPrompt = ComposeSystemPrompt(_systemPrompt, request);
            var messages = new List<object> { new { role = "system", content = systemPrompt } };
            messages.AddRange(history.Select(message => (object)new
            {
                role = message.Role,
                content = message.Content
            }));
            messages.Add(new { role = "user", content = request.Text });

            var reasoning = Environment.GetEnvironmentVariable("ELLA_LOCAL_REASONING")
                ?.Trim().ToLowerInvariant();
            var enableThinking = reasoning == "on";
            var requestPayload = new
            {
                model = "local-gguf",
                messages,
                stream = true,
                max_tokens = 2048,
                temperature = 0.7,
                chat_template_kwargs = new { enable_thinking = enableThinking }
            };
            DiagnosticLog.Write("llama.http.request", "POST /v1/chat/completions", new
            {
                endpoint = endpoint.ToString(),
                enableThinking,
                payload = requestPayload
            });
            using var httpRequest = new HttpRequestMessage(
                HttpMethod.Post, new Uri(endpoint, "/v1/chat/completions"))
            {
                Content = JsonContent.Create(requestPayload)
            };
            using var response = await _httpClient.SendAsync(
                httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            DiagnosticLog.Write("llama.http.response", "Response headers received", new
            {
                status = (int)response.StatusCode,
                response.ReasonPhrase,
                contentType = response.Content.Headers.ContentType?.ToString()
            });
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new BackendUnavailableException(
                    "llama_server_error",
                    $"llama.cpp returned {(int)response.StatusCode}: {detail}");
            }

            var completed = new StringBuilder();
            var reasoningChunks = 0;
            var parsedChunks = 0;
            string? finishReason = null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                DiagnosticLog.Write("llama.http.sse.raw", "Raw response line", new { line });
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                var data = line[5..].TrimStart();
                if (data == "[DONE]")
                {
                    DiagnosticLog.Write("llama.http.sse", "DONE received");
                    break;
                }

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(data);
                }
                catch (JsonException exception)
                {
                    throw new BackendUnavailableException(
                        "llama_invalid_stream",
                        $"llama.cpp returned malformed SSE JSON: {exception.Message}");
                }

                using (document)
                {
                    if (!document.RootElement.TryGetProperty("choices", out var choices) ||
                        choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                    {
                        continue;
                    }

                    var choice = choices[0];
                    if (choice.TryGetProperty("finish_reason", out var finish) &&
                        finish.ValueKind == JsonValueKind.String)
                    {
                        finishReason = finish.GetString();
                    }

                    JsonElement content = default;
                    var hasContent = false;
                    if (choice.TryGetProperty("delta", out var delta))
                    {
                        hasContent = delta.TryGetProperty("content", out content) &&
                                     content.ValueKind == JsonValueKind.String;
                        if (delta.TryGetProperty("reasoning_content", out var reasoningContent) &&
                            reasoningContent.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrEmpty(reasoningContent.GetString()))
                        {
                            ++reasoningChunks;
                            DiagnosticLog.Write("llama.parse.reasoning", "Reasoning chunk observed", new
                            {
                                chunk = reasoningContent.GetString(),
                                count = reasoningChunks
                            });
                        }
                    }
                    else if (choice.TryGetProperty("text", out content) &&
                             content.ValueKind == JsonValueKind.String)
                    {
                        hasContent = true;
                    }

                    if (!hasContent)
                    {
                        continue;
                    }

                    var text = content.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        ++parsedChunks;
                        completed.Append(text);
                        DiagnosticLog.Write("llama.parse.content", "Parsed content chunk", new
                        {
                            chunk = text,
                            count = parsedChunks
                        });
                        yield return text;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(completed.ToString()))
            {
                string diagnosticTail;
                lock (_serverDiagnostics)
                {
                    diagnosticTail = string.Join(" | ", _serverDiagnostics.TakeLast(8));
                }
                throw new BackendUnavailableException(
                    "llama_empty_response",
                    $"llama.cpp completed without assistant text (HTTP {(int)response.StatusCode}, " +
                    $"finish reason: {finishReason ?? "unknown"}, reasoning chunks: {reasoningChunks}). " +
                    (enableThinking && reasoningChunks > 0
                        ? "The model exhausted its response while thinking; select 'Faster replies — thinking off' or increase the token budget. "
                        : string.Empty) +
                    (string.IsNullOrWhiteSpace(diagnosticTail)
                        ? string.Empty
                        : $"llama-server diagnostics: {diagnosticTail}"));
            }

            DiagnosticLog.Write("llama.complete", "Local response complete", new
            {
                parsedChunks,
                finishReason,
                text = completed.ToString()
            });

        }
        finally
        {
            _turnLock.Release();
        }
    }

    internal static string ComposeSystemPrompt(string basePrompt, BrainRequest request)
    {
        if (AdultRoleplayPolicy.IsAdultRoleplay(request.Mode))
        {
            if (request.PromptLayers is null)
            {
                throw new BackendUnavailableException(
                    "adult_roleplay_prompt_missing",
                    "Ella could not construct the local Adult Roleplay prompt.");
            }
            return request.PromptLayers.CompleteInstructions;
        }

        return request.PromptLayers is null
            ? basePrompt
            : $"{basePrompt}\n\n{request.PromptLayers.CompleteInstructions}";
    }

    private async Task<Uri> EnsureServerAsync(CancellationToken cancellationToken)
    {
        if (_endpoint is not null)
        {
            return _endpoint;
        }
        if (_configuredEndpoint is not null)
        {
            await WaitForHealthAsync(_configuredEndpoint, cancellationToken);
            _endpoint = _configuredEndpoint;
            return _endpoint;
        }
        if (_serverExecutable is null || _modelPath is null)
        {
            throw new BackendUnavailableException(
                "llama_not_configured", "No local llama.cpp server or GGUF model is configured.");
        }

        var port = ReserveLoopbackPort();
        var startInfo = new ProcessStartInfo
        {
            FileName = _serverExecutable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "--model", _modelPath, "--host", "127.0.0.1", "--port", port.ToString(),
                     "--jinja", "--ctx-size", "4096", "--parallel", "1"
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var gpuSetting = Environment.GetEnvironmentVariable("ELLA_LOCAL_GPU")?.ToLowerInvariant();
        var useGpu = gpuSetting is not ("false" or "0" or "off");
        foreach (var argument in useGpu
                     ? new[] { "--gpu-layers", "all", "--flash-attn", "auto", "--fit", "on" }
                     : new[] { "--device", "none", "--gpu-layers", "0" })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var reasoning = Environment.GetEnvironmentVariable("ELLA_LOCAL_REASONING");
        if (reasoning is "on" or "off")
        {
            startInfo.ArgumentList.Add("--reasoning");
            startInfo.ArgumentList.Add(reasoning);
        }

        DiagnosticLog.Write("llama.process.start", "Starting llama-server", new
        {
            executable = startInfo.FileName,
            arguments = startInfo.ArgumentList.ToArray()
        });
        _serverProcess = Process.Start(startInfo)
            ?? throw new BackendUnavailableException(
                "llama_start_failed", "Could not start llama-server.");
        _serverProcess.OutputDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                RecordServerDiagnostic("stdout", eventArgs.Data);
            }
        };
        _serverProcess.ErrorDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                RecordServerDiagnostic("stderr", eventArgs.Data);
            }
        };
        var launchedProcess = _serverProcess;
        launchedProcess.Exited += (_, _) => DiagnosticLog.Write(
            "llama.process.exit", "llama-server exited", new { launchedProcess.ExitCode });
        _serverProcess.EnableRaisingEvents = true;
        _serverProcess.BeginOutputReadLine();
        _serverProcess.BeginErrorReadLine();
        var endpoint = new Uri($"http://127.0.0.1:{port}");
        try
        {
            await WaitForHealthAsync(endpoint, cancellationToken);
            _endpoint = endpoint;
        }
        catch
        {
            if (!_serverProcess.HasExited)
            {
                _serverProcess.Kill(entireProcessTree: true);
                await _serverProcess.WaitForExitAsync(CancellationToken.None);
            }
            _serverProcess.Dispose();
            _serverProcess = null;
            throw;
        }
        return _endpoint;
    }

    private void RecordServerDiagnostic(string channel, string line)
    {
        lock (_serverDiagnostics)
        {
            _serverDiagnostics.Enqueue($"{channel}: {line}");
            while (_serverDiagnostics.Count > 100)
            {
                _serverDiagnostics.Dequeue();
            }
        }
        DiagnosticLog.Write($"llama.process.{channel}", line);
    }

    private async Task WaitForHealthAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        Exception? lastError = null;
        while (!timeout.IsCancellationRequested)
        {
            if (_serverProcess is { HasExited: true })
                throw new BackendUnavailableException("llama_start_failed",
                    "llama-server exited while loading the model. Check its compatibility with your installed llama.cpp version.");
            try
            {
                using var response = await _httpClient.GetAsync(new Uri(endpoint, "/health"), timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                lastError = exception;
            }
            await Task.Delay(100, timeout.Token);
        }
        throw new BackendUnavailableException(
            "llama_health_timeout",
            $"llama-server did not become healthy: {lastError?.Message ?? "timeout"}");
    }

    internal static Uri ValidateLoopbackEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp || !IPAddress.TryParse(uri.Host, out var address) ||
            !IPAddress.IsLoopback(address))
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttp || uri.Host != "localhost")
            {
                throw new BackendUnavailableException(
                    "unsafe_llama_endpoint",
                    "LOCAL mode only permits an HTTP llama.cpp endpoint on loopback.");
            }
        }
        return uri;
    }

    private static int ReserveLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string? FindExecutable(string? configured, IEnumerable<string> names)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return names.SelectMany(name => path.Split(Path.PathSeparator,
                    StringSplitOptions.RemoveEmptyEntries).Select(directory => Path.Combine(directory, name)))
            .FirstOrDefault(File.Exists);
    }

    public async ValueTask DisposeAsync()
    {
        _turnLock.Dispose();
        _httpClient.Dispose();
        if (_serverProcess is not null && !_serverProcess.HasExited)
        {
            _serverProcess.Kill(entireProcessTree: true);
            await _serverProcess.WaitForExitAsync();
        }
        _serverProcess?.Dispose();
    }

    private sealed record LocalMessage(string Role, string Content);
}

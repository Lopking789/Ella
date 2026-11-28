using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ella.Brain;

[SupportedOSPlatform("linux")]
internal sealed class BrainServer(
    string socketPath,
    BrainRouter router,
    VoiceCoordinator? voice,
    TtsCoordinator? tts,
    PersonalityProfileStore profiles,
    SqliteMemoryStore memory,
    string authenticationToken)
{
    private readonly string _socketPath = Path.GetFullPath(socketPath);
    private readonly BrainRouter _router = router;
    private readonly VoiceCoordinator? _voice = voice;
    private readonly TtsCoordinator? _tts = tts;
    private readonly PersonalityProfileStore _profiles = profiles;
    private readonly SqliteMemoryStore _memory = memory;
    private readonly ToolRegistry _tools = new();
    private readonly RosyCoordinator? _rosy = RosyCoordinator.TryCreate();
    private readonly byte[] _authenticationToken = Encoding.UTF8.GetBytes(authenticationToken);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Task? _speechTask;
    private CancellationTokenSource? _continuousVoiceCancellation;
    private Task? _continuousVoiceTask;
    private readonly SemaphoreSlim _voiceStopLock = new(1, 1);
    private CancellationTokenSource? _rosyCancellation;
    private Task? _rosyTask;
    private bool _socketBound;

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        PrepareSocketDirectory();

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
            _socketBound = true;
            File.SetUnixFileMode(_socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(1);

            using var client = await listener.AcceptAsync(cancellationToken);
            PeerCredentials.RequireCurrentUser(client);
            return await HandleClientAsync(client, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        finally
        {
            if (_socketBound)
            {
                File.Delete(_socketPath);
            }
        }
    }

    private async Task<int> HandleClientAsync(Socket client, CancellationToken cancellationToken)
    {
        await using var stream = new NetworkStream(client, ownsSocket: false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        var authenticated = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                await CancelRosyAsync();
                await CancelContinuousVoiceObserverAsync();
                await StopSpeechAsync();
                return 0;
            }
            if (line.Length > 1_048_576)
            {
                await SendAsync(writer, Protocol.Event("error", payload: new
                {
                    code = "message_too_large",
                    message = "Ella IPC messages are limited to 1 MiB."
                }));
                continue;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException exception)
            {
                await SendAsync(writer, Protocol.Event("error", payload: new
                {
                    code = "invalid_json",
                    message = exception.Message
                }));
                continue;
            }

            using (document)
            {
                try
                {
                var root = document.RootElement;
                var version = root.TryGetProperty("version", out var versionElement)
                    ? versionElement.GetInt32()
                    : 0;
                var type = root.TryGetProperty("type", out var typeElement)
                    ? typeElement.GetString()
                    : null;
                DiagnosticLog.Write("ipc.receive", "IPC request received", new
                {
                    type,
                    messageId = root.TryGetProperty("messageId", out var incomingMessageId)
                        ? incomingMessageId.GetString()
                        : null,
                    conversationId = root.TryGetProperty("conversationId", out var incomingConversationId)
                        ? incomingConversationId.GetString()
                        : null
                });

                if (!authenticated)
                {
                    if (type != "hello" || !ValidateAuthentication(root))
                    {
                        await SendAsync(writer, Protocol.Event("error", payload: new
                        {
                            code = "authentication_failed",
                            message = "Ella rejected the local IPC client."
                        }));
                        return 3;
                    }
                    authenticated = true;
                }

                if (version != Protocol.Version)
                {
                    await SendAsync(writer, Protocol.Event("error", payload: new
                    {
                        code = "unsupported_version",
                        supportedVersion = Protocol.Version
                    }));
                    continue;
                }

                switch (type)
                {
                    case "hello":
                        await SendAsync(writer, Protocol.Event("hello.ack", payload: new
                        {
                            service = "ella-brain",
                            protocolVersion = Protocol.Version,
                            routing = _router.Describe(),
                            voice = new
                            {
                                available = _voice is not null,
                                capture = "pipewire",
                                transcription = "whisper.cpp",
                                mode = "push-to-talk"
                            },
                            tts = new
                            {
                                available = _tts is not null,
                                engines = _tts?.EngineIds ?? [],
                                playback = "pipewire"
                            },
                            profiles = _profiles.Describe(),
                            memory = _memory.GetStats()
                            ,
                            rosy = new
                            {
                                available = _rosy is not null,
                                outputRoot = _rosy?.OutputRoot,
                                captionsAvailable = _rosy?.CaptionsAvailable ?? false,
                                whisperAvailable = _rosy?.WhisperAvailable ?? false,
                                whisperModel = _rosy?.WhisperModelName,
                                youtubeAvailable = _rosy?.YouTubeAvailable ?? false,
                                formats = new[] { "vertical-mp4" },
                                sourceTypes = new[] { "local-file", "direct-http-media", "youtube" }
                            }
                        }));
                        break;
                    case "chat.submit":
                        await HandleChatAsync(root, writer, cancellationToken);
                        break;
                    case "library.request":
                        await SendLibrarySnapshotAsync(writer);
                        break;
                    case "conversation.open":
                        await HandleConversationOpenAsync(root, writer);
                        break;
                    case "conversation.rename":
                        _memory.SetConversationTitle(
                            RequiredString(root.GetProperty("payload"), "conversationId") ?? string.Empty,
                            RequiredString(root.GetProperty("payload"), "title") ?? "New conversation");
                        await SendLibrarySnapshotAsync(writer);
                        break;
                    case "conversation.delete":
                        _memory.DeleteConversation(
                            RequiredString(root.GetProperty("payload"), "conversationId") ?? string.Empty);
                        await SendLibrarySnapshotAsync(writer);
                        break;
                    case "conversation.move":
                        _memory.SetConversationWorkspace(
                            RequiredString(root.GetProperty("payload"), "conversationId") ?? string.Empty,
                            RequiredString(root.GetProperty("payload"), "workspaceId") ?? string.Empty);
                        await SendLibrarySnapshotAsync(writer);
                        break;
                    case "workspace.add":
                        await HandleWorkspaceAddAsync(root, writer);
                        break;
                    case "memory.list":
                        await SendMemoriesAsync(writer);
                        break;
                    case "memory.add":
                        await HandleMemoryAddAsync(root, writer);
                        break;
                    case "memory.delete":
                        if (root.GetProperty("payload").TryGetProperty("id", out var memoryId) &&
                            memoryId.TryGetInt64(out var parsedMemoryId))
                        {
                            _memory.DeleteMemory(parsedMemoryId);
                        }
                        await SendMemoriesAsync(writer);
                        break;
                    case "voice.capture.start":
                        await HandleVoiceStartAsync(root, writer, cancellationToken);
                        break;
                    case "voice.capture.stop":
                        await HandleVoiceStopAsync(writer, cancellationToken);
                        break;
                    case "voice.output.stop":
                        await StopSpeechAsync();
                        await SendAsync(writer, Protocol.Event("voice.output.stopped", payload: new
                        {
                            reason = "requested"
                        }));
                        break;
                    case "tool.catalog.request":
                        await SendAsync(writer, Protocol.Event("tool.catalog", payload: new
                        {
                            tools = _tools.Catalog()
                        }));
                        break;
                    case "tool.execute":
                        await HandleToolAsync(root, writer, cancellationToken);
                        break;
                    case "rosy.create":
                        if (_rosyTask is { IsCompleted: false })
                        {
                            await SendAsync(writer, Protocol.Event("error",
                                RequiredString(root, "messageId"),
                                RequiredString(root, "conversationId"), new
                                {
                                    code = "rosy_busy",
                                    message = "Rosy is already creating clips.",
                                    rosy = true
                                }));
                            break;
                        }
                        _rosyCancellation?.Dispose();
                        _rosyCancellation =
                            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        _rosyTask = HandleRosyCreateAsync(
                            root.Clone(), writer, _rosyCancellation.Token);
                        break;
                    case "rosy.preview":
                        _ = HandleRosyPreviewAsync(root.Clone(), writer, cancellationToken);
                        break;
                    case "rosy.cancel":
                        _rosyCancellation?.Cancel();
                        break;
                    case "shutdown.request":
                        await CancelRosyAsync();
                        await CancelContinuousVoiceObserverAsync();
                        await StopSpeechAsync();
                        await SendAsync(writer, Protocol.Event("shutdown.ack", payload: new
                        {
                            reason = "requested_by_ui"
                        }));
                        return 0;
                    default:
                        await SendAsync(writer, Protocol.Event("error", payload: new
                        {
                            code = "unknown_type",
                            receivedType = type
                        }));
                        break;
                }
                }
                catch (Exception exception) when (exception is InvalidOperationException
                    or KeyNotFoundException or FormatException or JsonException)
                {
                    await SendAsync(writer, Protocol.Event("error", payload: new
                    {
                        code = "invalid_request",
                        message = "Ella received a request with invalid fields."
                    }));
                }
            }
        }

        return 0;
    }

    private Task SendLibrarySnapshotAsync(StreamWriter writer) =>
        SendAsync(writer, Protocol.Event("library.snapshot", payload: new
        {
            conversations = _memory.ListConversations(),
            workspaces = _memory.ListWorkspaces(),
            memory = _memory.GetStats()
        }));

    private async Task HandleConversationOpenAsync(JsonElement root, StreamWriter writer)
    {
        var payload = root.GetProperty("payload");
        var conversationId = RequiredString(payload, "conversationId") ?? string.Empty;
        var conversation = _memory.GetConversation(conversationId);
        if (conversation is null)
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = "conversation_not_found",
                message = "That conversation is no longer available."
            }));
            return;
        }
        await SendAsync(writer, Protocol.Event("conversation.loaded", payload: new
        {
            conversation.Summary,
            conversation.Messages,
            conversation.Artifacts
        }));
    }

    private async Task HandleWorkspaceAddAsync(JsonElement root, StreamWriter writer)
    {
        var payload = root.GetProperty("payload");
        var path = RequiredString(payload, "path") ?? string.Empty;
        if (!Directory.Exists(path))
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = "workspace_not_found",
                message = "Choose an existing workspace folder."
            }));
            return;
        }
        var workspace = _memory.SaveWorkspace(path, RequiredString(payload, "name"));
        await SendAsync(writer, Protocol.Event("workspace.selected", payload: workspace));
        await SendLibrarySnapshotAsync(writer);
    }

    private Task SendMemoriesAsync(StreamWriter writer) =>
        SendAsync(writer, Protocol.Event("memory.snapshot", payload: new
        {
            items = _memory.ListMemories(),
            stats = _memory.GetStats()
        }));

    private async Task HandleMemoryAddAsync(JsonElement root, StreamWriter writer)
    {
        var payload = root.GetProperty("payload");
        var content = RequiredString(payload, "content")?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(content))
        {
            var projectPath = RequiredString(payload, "projectPath") ?? string.Empty;
            var localOnly = payload.TryGetProperty("localOnly", out var local) &&
                            local.ValueKind == JsonValueKind.True;
            _memory.AddMemory(content, projectPath, localOnly);
        }
        await SendMemoriesAsync(writer);
    }

    private async Task HandleVoiceStartAsync(
        JsonElement root,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        await StopSpeechAsync();
        if (_voice is null)
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = "voice_unavailable",
                message = "Configure whisper.cpp and a local Whisper model in Settings."
            }));
            return;
        }
        try
        {
            var continuous = root.TryGetProperty("payload", out var payload) &&
                             payload.TryGetProperty("continuous", out var continuousElement) &&
                             continuousElement.ValueKind == JsonValueKind.True;
            await _voice.StartCaptureAsync(continuous, cancellationToken);
            await SendAsync(writer, Protocol.Event("voice.capture.started", payload: new
            {
                sampleRate = 16000,
                channels = 1,
                localOnly = true,
                continuous
            }));
            if (continuous)
            {
                _continuousVoiceCancellation =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _continuousVoiceTask = ObserveContinuousCaptureAsync(
                    writer, cancellationToken, _continuousVoiceCancellation.Token);
            }
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = exception.Code,
                message = exception.Message
            }));
        }
    }

    private async Task HandleVoiceStopAsync(StreamWriter writer, CancellationToken cancellationToken)
    {
        if (_voice is null)
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = "voice_unavailable",
                message = "Configure whisper.cpp and a local Whisper model in Settings."
            }));
            return;
        }
        await CancelContinuousVoiceObserverAsync();
        await CompleteVoiceCaptureAsync(writer, cancellationToken);
    }

    private async Task CompleteVoiceCaptureAsync(
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        await _voiceStopLock.WaitAsync(cancellationToken);
        try
        {
            if (_voice is null || !_voice.HasCaptureSession)
            {
                return;
            }
            await SendAsync(writer, Protocol.Event("voice.capture.stopped", payload: new
            {
                state = "transcribing",
                localOnly = true
            }));
            var text = await _voice.StopAndTranscribeAsync(cancellationToken);
            await SendAsync(writer, Protocol.Event("voice.transcription", payload: new
            {
                text,
                engine = "whisper.cpp",
                localOnly = true
            }));
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = exception.Code,
                message = exception.Message
            }));
        }
        finally
        {
            _voiceStopLock.Release();
        }
    }

    private async Task ObserveContinuousCaptureAsync(
        StreamWriter writer,
        CancellationToken serverCancellation,
        CancellationToken observerCancellation)
    {
        try
        {
            await _voice!.WaitForCaptureExitAsync(observerCancellation);
            await CompleteVoiceCaptureAsync(writer, serverCancellation);
        }
        catch (OperationCanceledException) when (observerCancellation.IsCancellationRequested)
        {
        }
    }

    private async Task CancelContinuousVoiceObserverAsync()
    {
        var task = _continuousVoiceTask;
        _continuousVoiceCancellation?.Cancel();
        _continuousVoiceTask = null;
        _continuousVoiceCancellation?.Dispose();
        _continuousVoiceCancellation = null;
        if (task is not null)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task HandleChatAsync(
        JsonElement root,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        var messageId = RequiredString(root, "messageId");
        var conversationId = RequiredString(root, "conversationId");
        if (!root.TryGetProperty("payload", out var payload))
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = "missing_payload" }));
            return;
        }

        var text = RequiredString(payload, "text");
        var mode = RequiredString(payload, "brainMode") ?? "SOL";
        var profile = _profiles.Resolve(RequiredString(payload, "profileId"));
        var requestedLocalOnly = payload.TryGetProperty("localOnly", out var localOnlyElement) &&
                                 localOnlyElement.ValueKind == JsonValueKind.True;
        var workspaceId = RequiredString(payload, "workspaceId") ?? string.Empty;
        var adultRoleplayEnabled =
            payload.TryGetProperty("adultRoleplayEnabled", out var adultPreference) &&
            adultPreference.ValueKind == JsonValueKind.True;
        var localMode = AdultRoleplayPolicy.IsLocal(mode);
        var localOnly = localMode || requestedLocalOnly;
        DiagnosticLog.Write("brain.chat.receive", "Chat prompt received", new
        {
            messageId,
            conversationId,
            text,
            mode,
            localOnly
        });
        if (string.IsNullOrWhiteSpace(messageId) ||
            string.IsNullOrWhiteSpace(conversationId) ||
            string.IsNullOrWhiteSpace(text))
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = "invalid_chat_request" }));
            return;
        }

        if (localOnly && !localMode)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new
                {
                    code = "local_only_requires_local_brain",
                    message = "Switch to LOCAL before sending a LOCAL ONLY conversation."
                }));
            return;
        }

        IReadOnlyList<ConversationTurn> history;
        try
        {
            _memory.EnsureConversation(conversationId, mode, profile.Id, localOnly);
            _memory.SetConversationTitle(conversationId, text, onlyIfMissing: true);
            if (!string.IsNullOrWhiteSpace(workspaceId))
            {
                _memory.SetConversationWorkspace(conversationId, workspaceId);
            }
            history = _memory.GetPromptHistory(conversationId, localMode);
            _memory.AddMessage(conversationId, messageId, "user", text, mode, localOnly);
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = exception.Code, message = exception.Message }));
            return;
        }

        ConversationStyleState styleState;
        EllaPromptLayers promptLayers;
        try
        {
            styleState = NaturalConversationStyle.BuildState(text, history);
            promptLayers = NaturalConversationStyle.BuildPromptLayers(
                profile, mode, adultRoleplayEnabled, styleState);
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = exception.Code, message = exception.Message }));
            return;
        }

        IBrainBackend backend;
        try
        {
            backend = _router.Resolve(mode);
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = exception.Code, message = exception.Message }));
            return;
        }

        await SendAsync(writer, Protocol.Event("response.start", messageId, conversationId,
            new
            {
                backend = backend.Id,
                backendName = backend.DisplayName,
                brainMode = mode,
                responseLengthTarget = styleState.ResponseLengthTarget,
                detectedTone = styleState.Tone
            }));

        var generatedTokenEvents = 0;
        var rawDraft = new StringBuilder();
        try
        {
            await foreach (var token in backend.StreamResponseAsync(
                               new BrainRequest(
                                   text,
                                   mode,
                                   conversationId,
                                   messageId,
                                   promptLayers,
                                   history),
                               cancellationToken))
            {
                rawDraft.Append(token);
                DiagnosticLog.Write("brain.stream.chunk", "Backend chunk received", new
                {
                    sequence = generatedTokenEvents,
                    token
                });
                ++generatedTokenEvents;
            }
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = exception.Code, message = exception.Message }));
            return;
        }
        catch (Exception exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = "backend_failure", message = exception.Message }));
            return;
        }

        if (generatedTokenEvents == 0 || string.IsNullOrWhiteSpace(rawDraft.ToString()))
        {
            DiagnosticLog.Write("brain.complete.error", "Backend produced an empty response", new
            {
                backend = backend.Id,
                sequence = generatedTokenEvents,
                text = rawDraft.ToString()
            });
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new
                {
                    code = "empty_backend_response",
                    message = $"{backend.DisplayName} completed without generating assistant text. " +
                              "Check the local model's llama.cpp output and reasoning settings."
                }));
            return;
        }

        var naturalized = NaturalConversationStyle.Cleanup(rawDraft.ToString(), styleState, history);
        await SendAsync(writer, Protocol.Event(
            "naturalness.metrics", messageId, conversationId, new
            {
                responseLengthTarget = naturalized.Metrics.ResponseLengthTarget,
                detectedTone = naturalized.Metrics.DetectedTone,
                repetitionScore = naturalized.Metrics.RepetitionScore,
                narrationPercentage = naturalized.Metrics.NarrationPercentage,
                followUpQuestionNecessary = naturalized.Metrics.FollowUpQuestionNecessary,
                blockedPhrases = naturalized.Metrics.BlockedPhrases
            }));

        var sequence = 0;
        foreach (var chunk in NaturalConversationStyle.ChunkForStreaming(naturalized.Text))
        {
            await SendAsync(writer, Protocol.Event("response.delta", messageId, conversationId,
                new { delta = chunk, sequence }));
            ++sequence;
        }

        _memory.AddMessage(
            conversationId,
            messageId,
            "assistant",
            naturalized.Text,
            mode,
            localOnly);

        DiagnosticLog.Write("brain.complete", "Final assistant response", new
        {
            messageId,
            sequence,
            rawText = rawDraft.ToString(),
            text = naturalized.Text,
            naturalized.Metrics
        });

        await SendAsync(writer, Protocol.Event("response.end", messageId, conversationId,
            new
            {
                finishReason = "stop",
                tokenEvents = sequence,
                generatedTokenEvents,
                profileId = profile.Id,
                localOnly,
                memory = _memory.GetStats()
            }));

        if (_tts is not null && naturalized.Text.Length > 0)
        {
            _speechTask = SpeakResponseAsync(
                naturalized.Text, profile.Voice, writer, cancellationToken);
        }
    }

    private async Task HandleToolAsync(
        JsonElement root,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        var messageId = RequiredString(root, "messageId") ?? Guid.NewGuid().ToString("N");
        var conversationId = RequiredString(root, "conversationId") ?? "tool-session";
        if (!root.TryGetProperty("payload", out var payload) ||
            !payload.TryGetProperty("parameters", out var parameters))
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = "invalid_tool_request", message = "Tool parameters are required." }));
            return;
        }

        var name = RequiredString(payload, "name") ?? string.Empty;
        var workspacePath = RequiredString(payload, "workspacePath") ?? string.Empty;
        var profile = _profiles.Resolve(RequiredString(payload, "profileId"));
        var confirmed = payload.TryGetProperty("confirmed", out var confirmation) &&
                        confirmation.ValueKind == JsonValueKind.True;
        try
        {
            var tool = _tools.Resolve(name);
            if (!profile.ToolPermissions.Contains(tool.Definition.Permission, StringComparer.Ordinal))
            {
                throw new BackendUnavailableException(
                    "tool_permission_denied",
                    $"The {profile.Name} profile does not grant {tool.Definition.Permission}.");
            }

            var risk = ToolRegistry.ToWireRisk(tool.Definition.Risk);
            if (ToolRegistry.RequiresConfirmation(tool.Definition.Risk) && !confirmed)
            {
                _memory.AddToolHistory(
                    conversationId, name, risk, parameters.GetRawText(), null, false);
                await SendAsync(writer, Protocol.Event(
                    "tool.confirmation.required", messageId, conversationId, new
                    {
                        name,
                        riskLevel = risk,
                        description = tool.Definition.Description,
                        parameters = JsonSerializer.Deserialize<object>(parameters.GetRawText()),
                        workspacePath,
                        profileId = profile.Id
                    }));
                return;
            }

            var workspace = WorkspacePolicy.ValidateRoot(workspacePath);
            var dataRoot = Environment.GetEnvironmentVariable("ELLA_DATA_DIR");
            if (string.IsNullOrWhiteSpace(dataRoot))
            {
                dataRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ella");
            }
            var context = new ToolContext(workspace, Path.Combine(dataRoot, "snapshots"));
            await SendAsync(writer, Protocol.Event("tool.activity.start", messageId, conversationId,
                new { name, riskLevel = risk }));
            var result = await tool.ExecuteAsync(parameters, context, cancellationToken);
            var serializedResult = JsonSerializer.Serialize(result, Protocol.JsonOptions);
            _memory.AddToolHistory(
                conversationId, name, risk, parameters.GetRawText(), serializedResult,
                confirmed || !ToolRegistry.RequiresConfirmation(tool.Definition.Risk));
            await SendAsync(writer, Protocol.Event("tool.result", messageId, conversationId,
                new
                {
                    name,
                    riskLevel = risk,
                    result.Success,
                    result.Summary,
                    result.Output,
                    result.Data
                }));
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = exception.Code, message = exception.Message, toolName = name }));
        }
        catch (Exception exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId,
                new { code = "tool_failure", message = exception.Message, toolName = name }));
        }
    }

    private async Task HandleRosyCreateAsync(
        JsonElement root,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        var messageId = RequiredString(root, "messageId") ?? Guid.NewGuid().ToString("N");
        var conversationId = RequiredString(root, "conversationId") ?? "rosy-session";
        if (_rosy is null)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId, new
            {
                code = "rosy_unavailable",
                message = "Rosy needs ffmpeg and ffprobe installed on this computer.",
                rosy = true
            }));
            return;
        }
        if (!root.TryGetProperty("payload", out var payload))
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId, new
            {
                code = "rosy_invalid_request",
                message = "Rosy needs a source video.",
                rosy = true
            }));
            return;
        }

        var source = RequiredString(payload, "source") ?? string.Empty;
        var clipCount = payload.TryGetProperty("clipCount", out var countElement) &&
                        countElement.TryGetInt32(out var parsedCount)
            ? parsedCount
            : 5;
        var clipSeconds = payload.TryGetProperty("clipSeconds", out var secondsElement) &&
                          secondsElement.TryGetInt32(out var parsedSeconds)
            ? parsedSeconds
            : 30;
        var captions = payload.TryGetProperty("captions", out var captionsElement) &&
                       captionsElement.ValueKind == JsonValueKind.True;
        var semanticRanking = payload.TryGetProperty("semanticRanking", out var semanticElement) &&
                              semanticElement.ValueKind == JsonValueKind.True;
        var brainMode = RequiredString(payload, "brainMode") ?? "LOCAL";
        var editing = payload.TryGetProperty("editing", out var editingElement) &&
                      editingElement.ValueKind == JsonValueKind.Object
            ? editingElement
            : default;
        string EditingString(string name, string fallback) =>
            editing.ValueKind == JsonValueKind.Object
                ? RequiredString(editing, name) ?? fallback
                : fallback;
        bool EditingBool(string name, bool fallback) =>
            editing.ValueKind == JsonValueKind.Object && editing.TryGetProperty(name, out var value)
                ? value.ValueKind == JsonValueKind.True ||
                  value.ValueKind != JsonValueKind.False && fallback
                : fallback;
        var editingOptions = new RosyEditingOptions(
            EditingString("preset", "TIKTOK"),
            EditingString("captionStyle", "TikTok Dynamic"),
            EditingString("captionAnimation", "Pop"),
            EditingString("captionPosition", "Lower Center"),
            editing.ValueKind == JsonValueKind.Object &&
            editing.TryGetProperty("captionWordsPerGroup", out var wordCount) &&
            wordCount.TryGetInt32(out var parsedWordCount) ? parsedWordCount : 4,
            EditingString("captionHighlightColor", "#39E75F"),
            EditingBool("smartReframe", true),
            EditingBool("removeDeadAir", true),
            EditingString("fillerCleanup", "Light"),
            EditingString("zoomPreset", "Subtle"),
            EditingBool("keywordEmphasis", true),
            EditingString("framingMode", "Adaptive"));

        try
        {
            await SendAsync(writer, Protocol.Event(
                "rosy.job.started", messageId, conversationId, new
                {
                    clipCount,
                    clipSeconds,
                    captions,
                    semanticRanking,
                    outputRoot = _rosy.OutputRoot
                }));
            var result = await _rosy.CreateClipsAsync(
                new RosyRequest(source, clipCount, clipSeconds, captions, semanticRanking,
                    editingOptions),
                (completed, total, status) => SendAsync(writer, Protocol.Event(
                    "rosy.job.progress", messageId, conversationId, new
                    {
                        completed,
                        total,
                        status
                    })),
                semanticRanking
                    ? (candidates, token) => RankRosyCandidatesAsync(
                        candidates, brainMode, conversationId, messageId, token)
                    : null,
                cancellationToken);
            var completionPayload = new
            {
                result.JobId,
                result.OutputDirectory,
                result.SourceDurationSeconds,
                result.CaptionsEnabled,
                result.SemanticRanked,
                clips = result.Clips.Select(clip => new
                {
                    clip.Index,
                    clip.StartSeconds,
                    clip.DurationSeconds,
                    clip.Score,
                    clip.SelectionReason,
                    clip.Captions,
                    clip.Path,
                    clip.ThumbnailPath,
                    clip.PreviewPath,
                    clip.Debug
                }).ToArray()
            };
            if (_memory.GetConversation(conversationId) is null)
            {
                var isLocal = brainMode.StartsWith("LOCAL", StringComparison.OrdinalIgnoreCase);
                _memory.EnsureConversation(conversationId, brainMode, "default", isLocal);
                _memory.SetConversationTitle(
                    conversationId,
                    IsYouTubeSource(source) ? "Rosy · YouTube clips" :
                        $"Rosy · {Path.GetFileNameWithoutExtension(source)}",
                    onlyIfMissing: true);
            }
            _memory.AddConversationArtifact(
                conversationId,
                "rosy.clip-batch",
                $"Rosy clips · {DateTime.Now:MMM d, h:mm tt}",
                JsonSerializer.Serialize(completionPayload, Protocol.JsonOptions));
            await SendAsync(writer, Protocol.Event(
                "rosy.job.completed", messageId, conversationId, completionPayload));
            await SendLibrarySnapshotAsync(writer);
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId, new
            {
                code = exception.Code,
                message = exception.Message,
                rosy = true
            }));
        }
        catch (OperationCanceledException)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId, new
            {
                code = "rosy_cancelled",
                message = "The Rosy job was cancelled.",
                rosy = true
            }));
        }
        catch (Exception exception)
        {
            await SendAsync(writer, Protocol.Event("error", messageId, conversationId, new
            {
                code = "rosy_failure",
                message = exception.Message,
                rosy = true
            }));
        }
    }

    private static bool IsYouTubeSource(string source) => RosyCoordinator.IsYouTubeUrl(source);

    private async Task HandleRosyPreviewAsync(
        JsonElement root,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        var messageId = RequiredString(root, "messageId") ?? Guid.NewGuid().ToString("N");
        var conversationId = RequiredString(root, "conversationId") ?? "rosy-preview";
        var source = root.TryGetProperty("payload", out var payload)
            ? RequiredString(payload, "source") ?? string.Empty
            : string.Empty;
        if (_rosy is null)
        {
            return;
        }
        try
        {
            var preview = await _rosy.PreviewSourceAsync(source, cancellationToken);
            await SendAsync(writer, Protocol.Event(
                "rosy.preview.ready", messageId, conversationId, preview));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await SendAsync(writer, Protocol.Event("rosy.preview.failed", messageId,
                conversationId, new { message = exception.Message }));
        }
    }

    private async Task<IReadOnlyList<int>> RankRosyCandidatesAsync(
        IReadOnlyList<RosySemanticCandidate> candidates,
        string brainMode,
        string conversationId,
        string messageId,
        CancellationToken cancellationToken)
    {
        var backend = _router.Resolve(brainMode);
        var candidateJson = JsonSerializer.Serialize(candidates, Protocol.JsonOptions);
        var prompt = $$"""
            Rank short-form video clip candidates for retention and shareability.
            Prefer a strong opening hook, one complete standalone idea, emotional or practical payoff,
            specificity, and minimal setup. Do not reward loudness by itself.
            Return ONLY a JSON array containing every candidate ID exactly once, best first.
            Candidates: {{candidateJson}}
            """;
        var response = new StringBuilder();
        await foreach (var chunk in backend.StreamResponseAsync(
                           new BrainRequest(
                               prompt, brainMode, $"{conversationId}:rosy-ranking",
                               $"{messageId}:rosy-ranking",
                               new EllaPromptLayers(
                                   "You are Rosy, Ella's precise short-form video editor.",
                                   "Internal ranking task.",
                                   "Rank only the supplied candidates.",
                                   "Return only valid JSON.")),
                           cancellationToken))
        {
            response.Append(chunk);
        }
        return ParseRosyRanking(response.ToString(), candidates);
    }

    internal static IReadOnlyList<int> ParseRosyRanking(
        string response,
        IReadOnlyList<RosySemanticCandidate> candidates)
    {
        var text = response.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline >= 0 && lastFence > firstNewline)
            {
                text = text[(firstNewline + 1)..lastFence].Trim();
            }
        }
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new BackendUnavailableException(
                "rosy_semantic_ranking_failed", "Ella returned an invalid Rosy ranking.");
        }
        var validIds = candidates.Select(candidate => candidate.Id).ToHashSet();
        var ranked = document.RootElement.EnumerateArray()
            .Where(element => element.TryGetInt32(out _))
            .Select(element => element.GetInt32())
            .Where(validIds.Contains)
            .Distinct()
            .ToList();
        foreach (var candidate in candidates.OrderByDescending(candidate => candidate.AudioScore))
        {
            if (!ranked.Contains(candidate.Id))
            {
                ranked.Add(candidate.Id);
            }
        }
        return ranked;
    }

    private async Task CancelRosyAsync()
    {
        var task = _rosyTask;
        _rosyCancellation?.Cancel();
        if (task is not null)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
        _rosyTask = null;
        _rosyCancellation?.Dispose();
        _rosyCancellation = null;
    }

    private static string? RequiredString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private bool ValidateAuthentication(JsonElement root)
    {
        if (!root.TryGetProperty("payload", out var payload))
        {
            return false;
        }
        var supplied = RequiredString(payload, "authenticationToken");
        if (supplied is null)
        {
            return false;
        }
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        return suppliedBytes.Length == _authenticationToken.Length &&
               CryptographicOperations.FixedTimeEquals(suppliedBytes, _authenticationToken);
    }

    private async Task SpeakResponseAsync(
        string text,
        VoiceProfile voiceProfile,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        await SendAsync(writer, Protocol.Event("voice.output.started", payload: new
        {
            requestedEngine = voiceProfile.Engine
        }));
        try
        {
            var engine = await _tts!.SpeakAsync(text, voiceProfile, cancellationToken);
            await SendAsync(writer, Protocol.Event("voice.output.completed", payload: new
            {
                engine
            }));
        }
        catch (OperationCanceledException)
        {
            await SendAsync(writer, Protocol.Event("voice.output.stopped", payload: new
            {
                reason = "interrupted"
            }));
        }
        catch (BackendUnavailableException exception)
        {
            await SendAsync(writer, Protocol.Event("error", payload: new
            {
                code = exception.Code,
                message = exception.Message
            }));
        }
    }

    private async Task StopSpeechAsync()
    {
        if (_tts is null)
        {
            return;
        }
        await _tts.StopAsync();
        if (_speechTask is not null)
        {
            try
            {
                await _speechTask;
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            _speechTask = null;
        }
    }

    private async Task SendAsync(StreamWriter writer, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            DiagnosticLog.Write("ipc.send", "IPC event sent", new
            {
                type = root.TryGetProperty("type", out var type) ? type.GetString() : null,
                messageId = root.TryGetProperty("messageId", out var messageId)
                    ? messageId.GetString()
                    : null,
                payload = root.TryGetProperty("payload", out var payload)
                    ? payload.Clone()
                    : default(JsonElement?)
            });
        }
        catch (JsonException exception)
        {
            DiagnosticLog.Write("ipc.send", "Could not inspect outgoing IPC event", new
            {
                exception.Message
            });
        }
        await _writeLock.WaitAsync();
        try
        {
            await writer.WriteLineAsync(json);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void PrepareSocketDirectory()
    {
        var directory = Path.GetDirectoryName(_socketPath)
            ?? throw new InvalidOperationException("The socket path needs a parent directory.");
        var directoryAlreadyExists = Directory.Exists(directory);
        Directory.CreateDirectory(directory);
        if (!directoryAlreadyExists)
        {
            File.SetUnixFileMode(directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        const UnixFileMode nonOwnerPermissions =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        if ((File.GetUnixFileMode(directory) & nonOwnerPermissions) != 0)
        {
            throw new InvalidOperationException(
                "The socket directory must not be accessible by group or other users.");
        }
    }

}

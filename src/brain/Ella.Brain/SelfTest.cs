using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Ella.Brain;

[SupportedOSPlatform("linux")]
internal static class SelfTest
{
    public static async Task<int> RunAsync()
    {
        var serialized = Protocol.Event("hello", payload: new { client = "self-test" });
        using var document = JsonDocument.Parse(serialized);
        if (document.RootElement.GetProperty("version").GetInt32() != Protocol.Version ||
            document.RootElement.GetProperty("type").GetString() != "hello")
        {
            Console.Error.WriteLine("Protocol envelope self-test failed.");
            return 1;
        }

        var rosyStarts = RosyCoordinator.BuildClipStarts(120.0, 30.0, 4);
        if (rosyStarts.Count != 4 || rosyStarts[0] != 0.0 || rosyStarts[^1] != 90.0)
        {
            Console.Error.WriteLine("Rosy clip planning self-test failed.");
            return 1;
        }
        var rosyEnergy = Enumerable.Repeat(0.01, 120).ToArray();
        for (var second = 60; second < 90; ++second)
        {
            rosyEnergy[second] = 0.25;
        }
        var smartMoments = RosyCoordinator.BuildSmartMoments(120.0, 20.0, 2, rosyEnergy);
        if (smartMoments.Count != 2 ||
            smartMoments.All(moment => moment.StartSeconds is < 40.0 or > 90.0))
        {
            Console.Error.WriteLine("Rosy content-aware ranking self-test failed.");
            return 1;
        }
        if (!RosyCoordinator.IsYouTubeUrl("https://www.youtube.com/watch?v=abc") ||
            !RosyCoordinator.IsYouTubeUrl("https://youtu.be/abc") ||
            !RosyCoordinator.IsYouTubeUrl("https://youtube.com/shorts/abc") ||
            RosyCoordinator.IsYouTubeUrl("https://example.com/video.mp4"))
        {
            Console.Error.WriteLine("Rosy YouTube URL detection self-test failed.");
            return 1;
        }
        if (!RosyCoordinator.TryParseDownloadProgress(
                "ROSY_PROGRESS|12582912|25165824|NA|1048576|12", out var rosyDownload) ||
            rosyDownload.DownloadedBytes != 12582912 || rosyDownload.TotalBytes != 25165824 ||
            rosyDownload.BytesPerSecond != 1048576 || rosyDownload.EtaSeconds != 12 ||
            !RosyCoordinator.FormatDownloadStatus(rosyDownload).Contains("12.0 MB / 24.0 MB") ||
            !RosyCoordinator.FormatDownloadStatus(rosyDownload).Contains("1.0 MB/s") ||
            !RosyCoordinator.FormatDownloadStatus(rosyDownload).Contains("00:12 left"))
        {
            Console.Error.WriteLine("Rosy YouTube download progress self-test failed.");
            return 1;
        }
        if (RosyCoordinator.EscapeFilterPath("/tmp/a:b's.srt") != "/tmp/a\\:b\\'s.srt")
        {
            Console.Error.WriteLine("Rosy subtitle path escaping self-test failed.");
            return 1;
        }
        const string sourceSrt = """
            1
            00:00:08,000 --> 00:00:14,000
            this is a punchy caption made for a vertical clip

            2
            00:00:16,000 --> 00:00:18,000
            keep watching
            """;
        var slicedSrt = RosyCoordinator.SliceSrt(sourceSrt, 10, 10);
        if (!slicedSrt.Contains("00:00:00,000 -->", StringComparison.Ordinal) ||
            !slicedSrt.Contains("THIS IS A PUNCHY CAPTION", StringComparison.Ordinal) ||
            !slicedSrt.Contains("KEEP WATCHING", StringComparison.Ordinal) ||
            slicedSrt.Contains("00:00:16,000", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Rosy TikTok caption slicing self-test failed.");
            return 1;
        }
        var rosyWords = RosyTranscriptParser.ParseSrt(slicedSrt);
        var rosyCaptionEvents = RosyCaptionEngine.BuildEvents(rosyWords, 4, true);
        if (rosyWords.Count < 4 || rosyCaptionEvents.Count != rosyWords.Count ||
            rosyCaptionEvents.All(item => item.HighlightedWord == 0) ||
            RosyPresetConfig.Resolve(RosyEditingOptions.TikTok).Name != "TIKTOK")
        {
            Console.Error.WriteLine("Rosy edit-plan caption engine self-test failed.");
            return 1;
        }
        var overlappingCaptionEvents = RosyCaptionEngine.BuildEvents(
        [
            new RosyTranscriptWord("FIRST", 0.00, 0.90),
            new RosyTranscriptWord(">>", 0.15, 0.35),
            new RosyTranscriptWord("SECOND", 0.40, 1.20),
            new RosyTranscriptWord("THIRD", 0.75, 1.35),
            new RosyTranscriptWord("FOURTH", 1.10, 1.55)
        ], 4, true);
        if (overlappingCaptionEvents.Count != 4 ||
            overlappingCaptionEvents.Zip(overlappingCaptionEvents.Skip(1))
                .Any(pair => pair.First.EndSeconds > pair.Second.StartSeconds + 0.0001) ||
            overlappingCaptionEvents.Any(caption =>
                caption.Words.Any(word => word.Text == ">>")))
        {
            Console.Error.WriteLine("Rosy overlapping-caption normalization self-test failed.");
            return 1;
        }
        var rosyAssPath = Path.Combine(Path.GetTempPath(), $"rosy-self-test-{Guid.NewGuid():N}.ass");
        try
        {
            await RosyCaptionEngine.WriteAssAsync(
                rosyAssPath, rosyCaptionEvents, RosyEditingOptions.TikTok, CancellationToken.None);
            var rosyAss = await File.ReadAllTextAsync(rosyAssPath);
            if (!rosyAss.Contains("PlayResY: 1920", StringComparison.Ordinal) ||
                !rosyAss.Contains("&H005FE739&", StringComparison.Ordinal) ||
                !rosyAss.Contains("\\t(0,110", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Rosy dynamic caption ASS self-test failed.");
                return 1;
            }
        }
        finally
        {
            File.Delete(rosyAssPath);
        }
        var silenceRanges = RosySilenceDetector.Parse(
            "[silencedetect] silence_start: 6.0\n[silencedetect] silence_end: 7.4 | silence_duration: 1.4",
            10);
        var editingWords = RosyTranscriptParser.ParseSrt("""
            1
            00:00:00,000 --> 00:00:02,000
            ordinary setup here

            2
            00:00:03,400 --> 00:00:08,000
            NEVER make this expensive mistake
            """);
        var editPlan = RosyEditPlanner.Build(
            100, 10, editingWords, silenceRanges,
            [new RosySubjectSample(4, 0.72, 0.8)], 1920, 1080,
            RosyEditingOptions.TikTok);
        if (editPlan.FinalDurationSeconds >= 10 || editPlan.SilenceRemovals.Count == 0 ||
            editPlan.Debug.HookAdjustmentSeconds <= 0 || editPlan.CaptionEvents.Count == 0 ||
            editPlan.Debug.FramingMode != "Balanced" ||
            !RosyRenderer.BuildFilter(editPlan, rosyAssPath, rosyAssPath, true)
                .Contains("drawbox=x=54:y=70", StringComparison.Ordinal) ||
            RosyTitleCard.Format("A very long source title that needs to wrap cleanly above the video")
                .Split('\n').Length != 2)
        {
            Console.Error.WriteLine("Rosy timeline editing self-test failed.");
            return 1;
        }
        var ffmpegPath = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, "ffmpeg"))
            .FirstOrDefault(File.Exists);
        if (ffmpegPath is not null && !await TestRosyRenderAsync(ffmpegPath))
        {
            Console.Error.WriteLine("Rosy FFmpeg edit-plan integration self-test failed.");
            return 1;
        }
        var whisperProbe = Path.Combine(
            Path.GetTempPath(), $"ggml-large-v3-turbo-q5_0-{Guid.NewGuid():N}.bin");
        try
        {
            await using var probe = new FileStream(whisperProbe, FileMode.CreateNew, FileAccess.Write);
            probe.SetLength(32L * 1024 * 1024);
            await probe.FlushAsync();
            if (RosyCoordinator.IsPlausibleWhisperModel(whisperProbe))
            {
                Console.Error.WriteLine("Rosy accepted an incomplete large Whisper model.");
                return 1;
            }
            probe.SetLength(500L * 1024 * 1024);
            await probe.FlushAsync();
            if (!RosyCoordinator.IsPlausibleWhisperModel(whisperProbe))
            {
                Console.Error.WriteLine("Rosy rejected a complete large Whisper model.");
                return 1;
            }
        }
        finally
        {
            File.Delete(whisperProbe);
        }
        var semanticCandidates = new[]
        {
            new RosySemanticCandidate(0, 0, 90, "ordinary setup"),
            new RosySemanticCandidate(1, 30, 60, "surprising complete insight")
        };
        var semanticOrder = BrainServer.ParseRosyRanking("```json\n[1, 0]\n```", semanticCandidates);
        if (!semanticOrder.SequenceEqual([1, 0]))
        {
            Console.Error.WriteLine("Rosy semantic ranking parser self-test failed.");
            return 1;
        }
        try
        {
            _ = RosyCoordinator.ValidateSource("not-a-video-source");
            Console.Error.WriteLine("Rosy accepted an invalid source.");
            return 1;
        }
        catch (BackendUnavailableException exception)
            when (exception.Code == "rosy_source_not_found")
        {
        }

        var backend = new MockBrainBackend();
        var chunks = new List<string>();
        await foreach (var chunk in backend.StreamResponseAsync(
                           new BrainRequest("self test", "SOL", "self-test-conversation", "self-test-message"),
                           CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        await backend.DisposeAsync();

        await using var forcedMockRouter = new BrainRouter(new MockBrainBackend(), null, null, null, true);
        if (forcedMockRouter.Resolve("LOCAL").Id != "mock-stream-v1")
        {
            Console.Error.WriteLine("Forced mock routing self-test failed.");
            return 1;
        }

        await using var productionRouter = new BrainRouter(new MockBrainBackend(), null, null, null, false);
        try
        {
            productionRouter.Resolve("LOCAL");
            Console.Error.WriteLine("Unavailable local mode was not rejected.");
            return 1;
        }
        catch (BackendUnavailableException exception) when (exception.Code == "local_backend_unavailable")
        {
        }

        const string ordinaryProfilePrompt = "Ordinary Ella profile.";
        if (AdultRoleplayPolicy.BuildSystemPrompt("LOCAL", ordinaryProfilePrompt, false) !=
            ordinaryProfilePrompt ||
            AdultRoleplayPolicy.BuildSystemPrompt("SOL", ordinaryProfilePrompt, true) !=
            ordinaryProfilePrompt)
        {
            Console.Error.WriteLine("Adult roleplay policy changed a general or cloud prompt.");
            return 1;
        }
        try
        {
            _ = AdultRoleplayPolicy.BuildSystemPrompt(
                AdultRoleplayPolicy.Mode, ordinaryProfilePrompt, false);
            Console.Error.WriteLine("Adult roleplay mode was available without its local preference.");
            return 1;
        }
        catch (BackendUnavailableException exception)
            when (exception.Code == "adult_roleplay_not_enabled")
        {
        }
        var adultPrompt = AdultRoleplayPolicy.BuildSystemPrompt(
            AdultRoleplayPolicy.Mode, ordinaryProfilePrompt, true);
        var requiredAdultPolicyTerms = new[]
        {
            "consensual adult fictional roleplay",
            "companion persona",
            "explicit sexual",
            "stay in character",
            "prefer natural spoken dialogue",
            "do not mechanically reuse",
            "generic romance",
            "policy explanations",
            "customer-service question",
            "minors",
            "coercion",
            "exploitation",
            "sexual violence",
            "identifiable real people",
            "uncensored or guaranteed to comply"
        };
        var missingAdultPolicyTerms = requiredAdultPolicyTerms
            .Where(term => !adultPrompt.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (missingAdultPolicyTerms.Length > 0)
        {
            Console.Error.WriteLine(
                $"Adult roleplay local prompt policy self-test failed. Missing: " +
                string.Join(", ", missingAdultPolicyTerms));
            return 1;
        }

        var adultLayers = new EllaPromptLayers(
            ordinaryProfilePrompt,
            AdultRoleplayPolicy.BuildModeContext(
                AdultRoleplayPolicy.Mode, "Active companion profile.", true),
            "Tone: conversational. Target length: short.",
            NaturalConversationStyle.Constraints);
        var adultBrainRequest = new BrainRequest(
            "test", AdultRoleplayPolicy.Mode, "adult-prompt-test", "m-adult", adultLayers);
        var composedAdultPrompt = LlamaCppBackend.ComposeSystemPrompt(
            "generic assistant preamble", adultBrainRequest);
        if (!composedAdultPrompt.Contains(ordinaryProfilePrompt, StringComparison.Ordinal) ||
            !composedAdultPrompt.Contains("prefer natural spoken dialogue", StringComparison.OrdinalIgnoreCase) ||
            !composedAdultPrompt.Contains("Target length: short", StringComparison.Ordinal) ||
            composedAdultPrompt.Contains("generic assistant preamble", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Adult roleplay prompt was diluted by the generic local prompt.");
            return 1;
        }

        var adultLocal = new ScriptedBackend("adult-local-test", ["harmless adult fiction"]);
        await using (var adultRouter = new BrainRouter(
                         new MockBrainBackend(), null, null, adultLocal, false))
        {
            if (adultRouter.Resolve(AdultRoleplayPolicy.Mode).Id != "adult-local-test")
            {
                Console.Error.WriteLine("Adult roleplay mode did not resolve to the local backend.");
                return 1;
            }
        }

        var pass = AstraReviewingBackend.ParseReview("PASS");
        var revise = AstraReviewingBackend.ParseReview("REVISE: Fix the unsafe assumption.");
        if (!pass.Passed || revise.Passed || revise.Instructions != "Fix the unsafe assumption.")
        {
            Console.Error.WriteLine("Astra review decision parsing self-test failed.");
            return 1;
        }

        var scriptedSol = new ScriptedBackend("sol-test", ["initial draft", "corrected result"]);
        var scriptedAstra = new ScriptedBackend("astra-test", ["REVISE: Correct it.", "PASS"]);
        await using (var reviewPipeline = new AstraReviewingBackend(scriptedSol, scriptedAstra, 3))
        {
            var reviewedResult = new StringBuilder();
            await foreach (var chunk in reviewPipeline.StreamResponseAsync(
                               new BrainRequest("important request", "SOL + ASTRA", "review-test", "m1"),
                               CancellationToken.None))
            {
                reviewedResult.Append(chunk);
            }

            if (reviewedResult.ToString() != "corrected result" ||
                scriptedSol.RequestCount != 2 || scriptedAstra.RequestCount != 2)
            {
                Console.Error.WriteLine("Bounded Sol/Astra review pipeline self-test failed.");
                return 1;
            }
        }
        await scriptedSol.DisposeAsync();

        const string whisperJson =
            "{\"transcription\":[{\"text\":\" Hello\"},{\"text\":\" Ella \"}]}";
        if (VoiceCoordinator.ParseTranscript(whisperJson) != "Hello Ella")
        {
            Console.Error.WriteLine("whisper.cpp JSON parsing self-test failed.");
            return 1;
        }

        var parsedProfile = PersonalityProfileStore.Parse("test", """
            {
              "schemaVersion": 1,
              "name": "Test Ella",
              "systemPrompt": "Remain local.",
              "preferredBrain": "LOCAL",
              "responseStyle": "brief",
              "voice": {
                "engine": "kokoro",
                "voiceId": null,
                "expressiveness": 0.4,
                "speed": 1.0,
                "emotionalIntensity": 0.3
              },
              "toolPermissions": [],
              "memoryBehavior": "local_only_opt_in",
              "reviewRequirements": { "importantTasks": false, "maxRevisionCycles": 0 }
            }
            """);
        if (parsedProfile.Name != "Test Ella" || parsedProfile.Voice.Engine != "kokoro")
        {
            Console.Error.WriteLine("Personality profile parsing self-test failed.");
            return 1;
        }

        var naturalHistory = new[]
        {
            new ConversationTurn("user", "I'm back."),
            new ConversationTurn(
                "assistant", "Hey, sweetheart. I take a slow, steady breath and stay with you.")
        };
        var naturalState = NaturalConversationStyle.BuildState("lol okay", naturalHistory);
        var naturalDraft = """
            Sweetheart, I take a slow, steady breath. My eyes soften as the room feels warmer.
            Yeah, okay—that was actually pretty funny. What do you want me to do next?
            """;
        var naturalized = NaturalConversationStyle.Cleanup(
            naturalDraft, naturalState, naturalHistory);
        if (!naturalState.ResponseLengthTarget.StartsWith("very short", StringComparison.Ordinal) ||
            naturalState.Tone != "playful and casual" ||
            naturalized.Text.Contains("slow, steady breath", StringComparison.OrdinalIgnoreCase) ||
            naturalized.Text.Contains("sweetheart", StringComparison.OrdinalIgnoreCase) ||
            naturalized.Text.EndsWith("?", StringComparison.Ordinal) ||
            naturalized.Metrics.BlockedPhrases.Count < 2)
        {
            Console.Error.WriteLine("Natural conversation cleanup self-test failed.");
            return 1;
        }
        var naturalLayers = NaturalConversationStyle.BuildPromptLayers(
            parsedProfile, "LOCAL", false, naturalState);
        if (!naturalLayers.PermanentPersonality.Contains("Remain local", StringComparison.Ordinal) ||
            !naturalLayers.ConversationState.Contains("playful and casual", StringComparison.Ordinal) ||
            !naturalLayers.StyleConstraints.Contains("1–4 sentences", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Natural prompt layer separation self-test failed.");
            return 1;
        }

        var ttsEngine = new ChatterboxEngine("/bin/false", null);
        var ttsStart = ttsEngine.BuildStartInfo(
            "/tmp/ella text.txt", "/tmp/ella voice.wav", parsedProfile.Voice);
        if (ttsStart.UseShellExecute ||
            !ttsStart.ArgumentList.Contains("/tmp/ella text.txt") ||
            !ttsStart.ArgumentList.Contains("--emotional-intensity"))
        {
            Console.Error.WriteLine("Structured TTS process invocation self-test failed.");
            return 1;
        }

        var memoryDirectory = Path.Combine(Path.GetTempPath(), $"ella-memory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(memoryDirectory);
        try
        {
            using var memory = new SqliteMemoryStore(Path.Combine(memoryDirectory, "ella.db"));
            memory.EnsureConversation("private", "LOCAL", "test", true);
            memory.AddMessage("private", "one", "user", "private text", "LOCAL", true);
            if (memory.GetPromptHistory("private", true).Count != 1 ||
                memory.GetPromptHistory("private", false).Count != 0 ||
                memory.GetStats().LocalOnlyMessages != 1)
            {
                Console.Error.WriteLine("SQLite local-only filtering self-test failed.");
                return 1;
            }
            memory.SetConversationTitle("private", "Private test chat");
            var workspace = memory.SaveWorkspace(memoryDirectory, "Test workspace");
            memory.SetConversationWorkspace("private", workspace.Id);
            var savedMemory = memory.AddMemory(
                "Remember the preferred clip style.", memoryDirectory, true);
            memory.AddConversationArtifact(
                "private", "rosy.clip-batch", "Rosy clips", "{\"clips\":[]}");
            var summaries = memory.ListConversations();
            var restored = memory.GetConversation("private");
            if (summaries.Count != 1 || summaries[0].Title != "Private test chat" ||
                summaries[0].WorkspaceId != workspace.Id || restored is null ||
                restored.Messages.Count != 1 || restored.Artifacts.Count != 1 ||
                restored.Artifacts[0].Kind != "rosy.clip-batch" ||
                memory.ListWorkspaces().Count != 1 ||
                memory.ListMemories().Count != 1)
            {
                Console.Error.WriteLine("Conversation library/workspace self-test failed.");
                return 1;
            }
            memory.DeleteMemory(savedMemory.Id);
            if (memory.ListMemories().Count != 0)
            {
                Console.Error.WriteLine("Memory management self-test failed.");
                return 1;
            }
            try
            {
                memory.EnsureConversation("private", "SOL", "test", false);
                Console.Error.WriteLine("LOCAL ONLY conversation was allowed into cloud mode.");
                return 1;
            }
            catch (BackendUnavailableException exception) when (exception.Code == "local_only_boundary")
            {
            }
            for (var index = 0; index < 501; ++index)
            {
                memory.EnsureConversation($"archived-{index}", "LOCAL", "default", false);
            }
            if (memory.GetConversation("archived-0")?.Summary.Id != "archived-0")
            {
                Console.Error.WriteLine("Older conversation lookup self-test failed.");
                return 1;
            }
        }
        finally
        {
            Directory.Delete(memoryDirectory, recursive: true);
        }

        var workspaceDirectory = Path.Combine(
            Path.GetTempPath(), $"ella-tools-test-{Guid.NewGuid():N}");
        var snapshotDirectory = Path.Combine(
            Path.GetTempPath(), $"ella-snapshots-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspaceDirectory);
        try
        {
            var projectFile = Path.Combine(workspaceDirectory, "hello.txt");
            await File.WriteAllTextAsync(projectFile, "before");
            var context = new ToolContext(workspaceDirectory, snapshotDirectory);
            var writeTool = new FilesWriteTool();
            using var writeParameters = JsonDocument.Parse(
                "{\"path\":\"hello.txt\",\"content\":\"after\"}");
            var writeResult = await writeTool.ExecuteAsync(
                writeParameters.RootElement, context, CancellationToken.None);
            var snapshotId = JsonSerializer.SerializeToElement(writeResult.Data)
                .GetProperty("snapshotId").GetString()!;
            if (await File.ReadAllTextAsync(projectFile) != "after")
            {
                Console.Error.WriteLine("Structured file write self-test failed.");
                return 1;
            }
            using var rollbackParameters = JsonDocument.Parse(
                $"{{\"snapshotId\":\"{snapshotId}\"}}");
            await new RollbackSnapshotTool().ExecuteAsync(
                rollbackParameters.RootElement, context, CancellationToken.None);
            if (await File.ReadAllTextAsync(projectFile) != "before")
            {
                Console.Error.WriteLine("Rollback snapshot self-test failed.");
                return 1;
            }
            try
            {
                _ = WorkspacePolicy.ResolvePath(workspaceDirectory, "../outside.txt", mayCreate: true);
                Console.Error.WriteLine("Workspace path escape was accepted.");
                return 1;
            }
            catch (BackendUnavailableException exception) when (exception.Code == "path_outside_workspace")
            {
            }
            var outsideDirectory = Path.Combine(snapshotDirectory, "outside");
            Directory.CreateDirectory(outsideDirectory);
            await File.WriteAllTextAsync(Path.Combine(outsideDirectory, "secret.txt"), "private");
            Directory.CreateSymbolicLink(Path.Combine(workspaceDirectory, "linked"), outsideDirectory);
            foreach (var relativePath in new[] { "linked/secret.txt", "linked/new.txt" })
            {
                try
                {
                    _ = WorkspacePolicy.ResolvePath(workspaceDirectory, relativePath,
                        mayCreate: relativePath.EndsWith("new.txt", StringComparison.Ordinal));
                    Console.Error.WriteLine("Workspace symlink path escape was accepted.");
                    return 1;
                }
                catch (BackendUnavailableException exception)
                    when (exception.Code == "path_outside_workspace")
                {
                }
            }
        }
        finally
        {
            Directory.Delete(workspaceDirectory, recursive: true);
            if (Directory.Exists(snapshotDirectory))
            {
                Directory.Delete(snapshotDirectory, recursive: true);
            }
        }

        if (LlamaCppBackend.ValidateLoopbackEndpoint("http://127.0.0.1:8080").Port != 8080)
        {
            Console.Error.WriteLine("Local llama.cpp endpoint validation failed.");
            return 1;
        }
        try
        {
            LlamaCppBackend.ValidateLoopbackEndpoint("https://example.com");
            Console.Error.WriteLine("Non-local llama.cpp endpoint was accepted.");
            return 1;
        }
        catch (BackendUnavailableException exception) when (exception.Code == "unsafe_llama_endpoint")
        {
        }

        var llamaHandler = new FakeLlamaHandler();
        await using (var llama = new LlamaCppBackend(
                         new Uri("http://127.0.0.1:18080"), null, null,
                         "private local test prompt", llamaHandler))
        {
            var localResult = new StringBuilder();
            await foreach (var chunk in llama.StreamResponseAsync(
                               new BrainRequest("private message", "LOCAL", "local-test", "m-local"),
                               CancellationToken.None))
            {
                localResult.Append(chunk);
            }
            if (localResult.ToString() != "Hello locally" ||
                !llamaHandler.RequestBody.Contains("private local test prompt", StringComparison.Ordinal) ||
                !llamaHandler.RequestBody.Contains("private message", StringComparison.Ordinal) ||
                !llamaHandler.RequestBody.Contains("\"enable_thinking\":false", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("llama.cpp streaming adapter self-test failed.");
                return 1;
            }
        }

        await using (var emptyLlama = new LlamaCppBackend(
                         new Uri("http://127.0.0.1:18080"), null, null,
                         "private local test prompt", new ReasoningOnlyLlamaHandler()))
        {
            try
            {
                await foreach (var _ in emptyLlama.StreamResponseAsync(
                                   new BrainRequest("hi", "LOCAL", "empty-local-test", "m-empty"),
                                   CancellationToken.None))
                {
                }
                Console.Error.WriteLine("Empty llama.cpp response was treated as success.");
                return 1;
            }
            catch (BackendUnavailableException exception)
                when (exception.Code == "llama_empty_response")
            {
            }
        }

        if (!await VerifyEmptyBackendIpcErrorAsync())
        {
            Console.Error.WriteLine("Empty backend IPC error self-test failed.");
            return 1;
        }

        if (chunks.Count < 2 || !string.Concat(chunks).Contains("self test", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Mock streaming self-test failed.");
            return 1;
        }

        Console.WriteLine($"Ella.Brain self-test passed ({chunks.Count} stream events). ");
        return 0;
    }

    private static async Task<bool> TestRosyRenderAsync(string ffmpegPath)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"rosy-render-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source.mp4");
            var output = Path.Combine(directory, "output.mp4");
            var captions = Path.Combine(directory, "captions.ass");
            var title = Path.Combine(directory, "title.txt");
            var sourceInfo = new ProcessStartInfo(ffmpegPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                         "testsrc2=size=640x360:rate=24", "-f", "lavfi", "-i",
                         "sine=frequency=440:sample_rate=48000", "-t", "3", "-c:v",
                         "libx264", "-preset", "ultrafast", "-c:a", "aac", "-y", source
                     })
            {
                sourceInfo.ArgumentList.Add(argument);
            }
            using (var process = new Process { StartInfo = sourceInfo })
            {
                if (!process.Start())
                {
                    return false;
                }
                var error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                _ = await error;
                if (process.ExitCode != 0)
                {
                    return false;
                }
            }
            var captionWords = new[]
            {
                new RosyTranscriptWord("NEVER", 0.1, 0.6),
                new RosyTranscriptWord("STOP", 0.6, 1.1)
            };
            var captionEvents = RosyCaptionEngine.BuildEvents(captionWords, 2, true);
            await RosyCaptionEngine.WriteAssAsync(
                captions, captionEvents, RosyEditingOptions.TikTok, CancellationToken.None);
            await File.WriteAllTextAsync(title, "A CLEAN TITLE");
            var segments = new[]
            {
                new RosyTimelineSegment(0, 1.25, 0, 1.25, 0.42, 1.0, "Balanced"),
                new RosyTimelineSegment(1.6, 3, 1.25, 2.65, 0.58, 1.06, "Balanced")
            };
            var plan = new RosyEditPlan(0, 3, 2.65, segments, captionEvents,
                [new RosySilenceRange(1.25, 1.6)],
                new RosyEditDebug(0, 3, 2.65, 0.35, "test", 2, 2, 1, 1, 0, "pending"));
            _ = await new RosyRenderer(ffmpegPath).RenderAsync(
                source, plan, output, captions, title, true, CancellationToken.None);
            return File.Exists(output) && new FileInfo(output).Length > 1000;
        }
        catch
        {
            return false;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<bool> VerifyEmptyBackendIpcErrorAsync()
    {
        var testDirectory = Path.Combine(
            Path.GetTempPath(), $"ella-empty-ipc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(testDirectory);
        File.SetUnixFileMode(
            testDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var socketPath = Path.Combine(testDirectory, "brain.sock");
        var authenticationToken = Guid.NewGuid().ToString("N");
        try
        {
            using var memory = new SqliteMemoryStore(Path.Combine(testDirectory, "ella.db"));
            await using var router = new BrainRouter(
                new MockBrainBackend(), null, null, new EmptyBackend(), false);
            var server = new BrainServer(
                socketPath,
                router,
                null,
                null,
                PersonalityProfileStore.Load(),
                memory,
                authenticationToken);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var serverTask = server.RunAsync(timeout.Token);
            try
            {
                using var socket = new Socket(
                    AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(
                    new UnixDomainSocketEndPoint(socketPath), timeout.Token);
                await using var stream = new NetworkStream(socket, ownsSocket: false);
                using var reader = new StreamReader(
                    stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
                await using var writer = new StreamWriter(
                    stream, new UTF8Encoding(false), 8192, leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                };

                await writer.WriteLineAsync(Protocol.Event(
                    "hello", payload: new { authenticationToken }));
                using var hello = JsonDocument.Parse(
                    await reader.ReadLineAsync(timeout.Token) ?? string.Empty);
                if (hello.RootElement.GetProperty("type").GetString() != "hello.ack")
                {
                    return false;
                }
                await writer.WriteLineAsync("{\"version\":\"1\",\"type\":\"library.list\"}");
                using var invalid = JsonDocument.Parse(
                    await reader.ReadLineAsync(timeout.Token) ?? string.Empty);
                if (invalid.RootElement.GetProperty("payload").GetProperty("code").GetString()
                    != "invalid_request")
                {
                    return false;
                }

                const string messageId = "empty-ipc-message";
                const string conversationId = "empty-ipc-conversation";
                await writer.WriteLineAsync(Protocol.Event(
                    "chat.submit",
                    messageId,
                    conversationId,
                    new
                    {
                        text = "hi",
                        brainMode = "LOCAL",
                        profileId = "default",
                        localOnly = true,
                        adultRoleplayEnabled = false
                    }));

                var sawStart = false;
                var sawExpectedError = false;
                var sawEnd = false;
                for (var eventIndex = 0; eventIndex < 3; ++eventIndex)
                {
                    using var response = JsonDocument.Parse(
                        await reader.ReadLineAsync(timeout.Token) ?? string.Empty);
                    var root = response.RootElement;
                    var type = root.GetProperty("type").GetString();
                    sawStart |= type == "response.start";
                    sawEnd |= type == "response.end";
                    if (type == "error" &&
                        root.GetProperty("payload").GetProperty("code").GetString() ==
                        "empty_backend_response")
                    {
                        sawExpectedError = true;
                        break;
                    }
                }

                await writer.WriteLineAsync(Protocol.Event(
                    "shutdown.request", payload: new { reason = "self_test" }));
                using var shutdown = JsonDocument.Parse(
                    await reader.ReadLineAsync(timeout.Token) ?? string.Empty);
                var serverExitCode = await serverTask.WaitAsync(timeout.Token);
                var stats = memory.GetStats();
                return sawStart && sawExpectedError && !sawEnd &&
                       shutdown.RootElement.GetProperty("type").GetString() == "shutdown.ack" &&
                       serverExitCode == 0 && stats.Messages == 1;
            }
            finally
            {
                if (!serverTask.IsCompleted)
                {
                    timeout.Cancel();
                    try
                    {
                        await serverTask;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    private sealed class ScriptedBackend : IBrainBackend
    {
        private readonly Queue<string> _responses;

        public ScriptedBackend(string id, IEnumerable<string> responses)
        {
            Id = id;
            _responses = new Queue<string>(responses);
        }

        public string Id { get; }
        public string DisplayName => Id;
        public int RequestCount { get; private set; }

        public async IAsyncEnumerable<string> StreamResponseAsync(
            BrainRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            ++RequestCount;
            yield return _responses.Dequeue();
            await Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class EmptyBackend : IBrainBackend
    {
        public string Id => "empty-test";
        public string DisplayName => "Empty test backend";

        public async IAsyncEnumerable<string> StreamResponseAsync(
            BrainRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeLlamaHandler : HttpMessageHandler
    {
        public string RequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/health")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"status\":\"ok\"}")
                };
            }

            RequestBody = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            const string stream =
                "data:{\"choices\":[{\"delta\":{\"content\":\"Hello \"}}]}\n\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"locally\"}}]}\n\n" +
                "data: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
            };
        }
    }

    private sealed class ReasoningOnlyLlamaHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"status\":\"ok\"}")
                });
            }

            const string stream =
                "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"thinking\"}}]}\n\n" +
                "data: {\"choices\":[{\"finish_reason\":\"length\",\"delta\":{}}]}\n\n" +
                "data: [DONE]\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
            });
        }
    }
}

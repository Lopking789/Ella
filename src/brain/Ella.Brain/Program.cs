using Ella.Brain;
using System.Runtime.InteropServices;

if (!OperatingSystem.IsLinux())
{
    Console.Error.WriteLine("Ella.Brain requires Linux Unix-domain sockets.");
    return 2;
}

if (args.Contains("--self-test", StringComparer.Ordinal))
{
    return await SelfTest.RunAsync();
}

var socketIndex = Array.IndexOf(args, "--socket");
if (socketIndex < 0 || socketIndex + 1 >= args.Length || string.IsNullOrWhiteSpace(args[socketIndex + 1]))
{
    Console.Error.WriteLine(
        "Usage: Ella.Brain --socket /absolute/path/to/brain.sock [--backend auto|mock|codex]");
    return 2;
}

var authenticationToken = Environment.GetEnvironmentVariable("ELLA_IPC_AUTH_TOKEN");
if (string.IsNullOrWhiteSpace(authenticationToken))
{
    Console.Error.WriteLine("Ella.Brain requires a per-run IPC authentication token.");
    return 2;
}

var backendIndex = Array.IndexOf(args, "--backend");
var backendMode = backendIndex >= 0 && backendIndex + 1 < args.Length
    ? args[backendIndex + 1]
    : "auto";
if (backendMode is not ("auto" or "mock" or "codex"))
{
    Console.Error.WriteLine("--backend must be one of: auto, mock, codex");
    return 2;
}

using var cancellation = new CancellationTokenSource();
// Qt sends SIGTERM when a busy turn cannot read the graceful shutdown request.
// Cancel inference so await-using can reap the model process before exiting.
using var termination = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    cancellation.Cancel();
});
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

var parentIndex = Array.IndexOf(args, "--parent-pid");
var parentMonitor = parentIndex >= 0 && parentIndex + 1 < args.Length &&
                    int.TryParse(args[parentIndex + 1], out var parentProcessId)
    ? MonitorParentAsync(parentProcessId, cancellation)
    : null;

try
{
    var mock = new MockBrainBackend();
    ICloudBrain? cloud = null;
    IBrainBackend? reviewedCloud = null;
    IBrainBackend? local = null;
    if (backendMode != "mock")
    {
        var codexPath = FindCodexExecutable();
        if (codexPath is not null)
        {
            cloud = new CodexChatGptBackend(
                codexPath,
                CodexChatGptBackend.SolModelId,
                "GPT-5.6 Sol via ChatGPT/Codex");
            var astra = new CodexChatGptBackend(
                codexPath,
                CodexChatGptBackend.AstraModelId,
                "GPT-6 Astra reviewer",
                "You are Ella's reviewer. Never call tools. Return only PASS or concise revision instructions.",
                "low");
            var configuredCycles = int.TryParse(
                Environment.GetEnvironmentVariable("ELLA_MAX_REVISION_CYCLES"), out var cycles)
                ? cycles
                : 3;
            reviewedCloud = new AstraReviewingBackend(cloud, astra, configuredCycles);
        }
        else if (backendMode == "codex")
        {
            Console.Error.WriteLine(
                "The Codex backend was requested, but no supported codex executable was found.");
            return 2;
        }
    }

    if (backendMode != "mock")
    {
        local = LlamaCppBackend.TryCreateFromEnvironment();
    }

    await using var router = new BrainRouter(mock, cloud, reviewedCloud, local, backendMode == "mock");
    await using var voice = VoiceCoordinator.TryCreateFromEnvironment(args[socketIndex + 1]);
    await using var tts = TtsCoordinator.TryCreateFromEnvironment(args[socketIndex + 1]);
    var profiles = PersonalityProfileStore.Load();
    var ephemeralTestMemory = backendMode == "mock" &&
                              string.IsNullOrWhiteSpace(
                                  Environment.GetEnvironmentVariable("ELLA_DATA_DIR"));
    var memoryPath = ResolveMemoryPath(args[socketIndex + 1], ephemeralTestMemory);
    using var memory = new SqliteMemoryStore(memoryPath);
    var server = new BrainServer(
        args[socketIndex + 1], router, voice, tts, profiles, memory, authenticationToken);
    var result = await server.RunAsync(cancellation.Token);
    cancellation.Cancel();
    if (parentMonitor is not null)
    {
        await parentMonitor;
    }
    if (ephemeralTestMemory)
    {
        memory.Dispose();
        DeleteSqliteFiles(memoryPath);
    }
    return result;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Ella.Brain fatal error: {exception.Message}");
    return 1;
}

static string? FindCodexExecutable()
{
    var configured = Environment.GetEnvironmentVariable("ELLA_CODEX_PATH");
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
    {
        return Path.GetFullPath(configured);
    }

    const string desktopCodex = "/usr/lib/chatgpt/resources/codex";
    if (File.Exists(desktopCodex))
    {
        return desktopCodex;
    }

    var path = Environment.GetEnvironmentVariable("PATH");
    if (string.IsNullOrWhiteSpace(path))
    {
        return null;
    }

    return path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(directory => Path.Combine(directory, "codex"))
        .FirstOrDefault(File.Exists);
}

static string ResolveMemoryPath(string socketPath, bool testMode)
{
    var configured = Environment.GetEnvironmentVariable("ELLA_DATA_DIR");
    if (!string.IsNullOrWhiteSpace(configured))
    {
        return Path.Combine(Path.GetFullPath(configured), "ella.db");
    }
    if (testMode)
    {
        return Path.ChangeExtension(Path.GetFullPath(socketPath), ".db");
    }
    var dataRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    return Path.Combine(dataRoot, "ella", "ella.db");
}

static void DeleteSqliteFiles(string databasePath)
{
    File.Delete(databasePath);
    File.Delete(databasePath + "-wal");
    File.Delete(databasePath + "-shm");
}

static async Task MonitorParentAsync(int parentProcessId, CancellationTokenSource cancellation)
{
    try
    {
        while (!cancellation.IsCancellationRequested)
        {
            if (!Directory.Exists($"/proc/{parentProcessId}"))
            {
                cancellation.Cancel();
                return;
            }
            await Task.Delay(250, cancellation.Token);
        }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
    }
}

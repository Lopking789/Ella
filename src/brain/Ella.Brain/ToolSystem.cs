using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ella.Brain;

internal enum ToolRisk
{
    ReadOnly,
    SafeWrite,
    SystemChange,
    Destructive
}

internal sealed record ToolDefinition(
    string Name,
    string Description,
    ToolRisk Risk,
    string Permission,
    object Parameters);

internal sealed record ToolContext(string WorkspaceRoot, string SnapshotRoot);

internal sealed record ToolResult(bool Success, string Summary, string Output, object? Data = null);

internal interface IEllaTool
{
    ToolDefinition Definition { get; }
    Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken);
}

internal sealed class ToolRegistry
{
    private readonly Dictionary<string, IEllaTool> _tools;

    public ToolRegistry()
    {
        IEllaTool[] tools =
        [
            new SystemInfoTool(),
            new FilesListTool(),
            new FilesReadTool(),
            new FilesWriteTool(),
            new ProjectCommandTool("project.build", "Build the configured CMake project.",
                "project.build", ToolRisk.SystemChange, "cmake", ["--build", "build", "--parallel"]),
            new ProjectCommandTool("project.test", "Run the configured CTest suite.",
                "project.test", ToolRisk.SystemChange, "ctest",
                ["--test-dir", "build", "--output-on-failure"]),
            new ProjectCommandTool("project.diff", "Preview the current Git working-tree diff.",
                "files.read", ToolRisk.ReadOnly, "git", ["diff", "--no-ext-diff", "--"]),
            new RollbackSnapshotTool()
        ];
        _tools = tools.ToDictionary(tool => tool.Definition.Name, StringComparer.Ordinal);
    }

    public object Catalog() => _tools.Values
        .Select(tool => new
        {
            tool.Definition.Name,
            tool.Definition.Description,
            riskLevel = ToWireRisk(tool.Definition.Risk),
            permissionRequirement = tool.Definition.Permission,
            tool.Definition.Parameters
        })
        .OrderBy(tool => tool.Name, StringComparer.Ordinal);

    public IEllaTool Resolve(string name) => _tools.TryGetValue(name, out var tool)
        ? tool
        : throw new BackendUnavailableException("unknown_tool", $"Unknown Ella tool: {name}");

    public static bool RequiresConfirmation(ToolRisk risk) => risk >= ToolRisk.SystemChange;

    public static string ToWireRisk(ToolRisk risk) => risk switch
    {
        ToolRisk.ReadOnly => "READ_ONLY",
        ToolRisk.SafeWrite => "SAFE_WRITE",
        ToolRisk.SystemChange => "SYSTEM_CHANGE",
        ToolRisk.Destructive => "DESTRUCTIVE",
        _ => throw new ArgumentOutOfRangeException(nameof(risk))
    };
}

internal static class WorkspacePolicy
{
    public static string ValidateRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new BackendUnavailableException("invalid_workspace", "Choose an existing workspace.");
        }
        return ResolveExisting(Path.GetFullPath(root));
    }

    public static string ResolvePath(string root, string relativePath, bool mayCreate = false)
    {
        _ = mayCreate;
        var validatedRoot = ValidateRoot(root);
        var candidate = Path.GetFullPath(Path.Combine(validatedRoot, relativePath));
        var resolved = ResolveExisting(candidate);
        if (resolved != validatedRoot &&
            !resolved.StartsWith(validatedRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new BackendUnavailableException(
                "path_outside_workspace", "The requested path leaves the selected workspace.");
        }
        return resolved;
    }

    private static string ResolveExisting(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var current = Path.GetPathRoot(fullPath)!;
        foreach (var component in fullPath[current.Length..].Split(
                     Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (!File.Exists(current) && !Directory.Exists(current))
                continue;
            FileSystemInfo info = Directory.Exists(current)
                ? new DirectoryInfo(current) : new FileInfo(current);
            current = Path.GetFullPath(info.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                                       ?? current);
        }
        return current;
    }
}

internal sealed class SystemInfoTool : IEllaTool
{
    public ToolDefinition Definition { get; } = new(
        "system.info",
        "Read non-sensitive operating-system and runtime information.",
        ToolRisk.ReadOnly,
        "system.info",
        new { type = "object", additionalProperties = false });

    public Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        _ = parameters;
        _ = context;
        cancellationToken.ThrowIfCancellationRequested();
        var output = $"OS: {RuntimeInformation.OSDescription}\n" +
                     $"Architecture: {RuntimeInformation.OSArchitecture}\n" +
                     $"Processors: {Environment.ProcessorCount}\n" +
                     $".NET: {Environment.Version}";
        return Task.FromResult(new ToolResult(true, "System information read.", output));
    }
}

internal sealed class FilesListTool : IEllaTool
{
    public ToolDefinition Definition { get; } = new(
        "files.list",
        "List files inside the selected project workspace.",
        ToolRisk.ReadOnly,
        "files.read",
        new { type = "object", properties = new { path = new { type = "string" } } });

    public Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        var relative = ToolJson.OptionalString(parameters, "path") ?? ".";
        var directory = WorkspacePolicy.ResolvePath(context.WorkspaceRoot, relative);
        if (!Directory.Exists(directory))
        {
            throw new BackendUnavailableException("not_a_directory", "The requested project path is not a directory.");
        }
        var root = WorkspacePolicy.ValidateRoot(context.WorkspaceRoot);
        var entries = Directory.EnumerateFileSystemEntries(directory)
            .Where(path => Path.GetFileName(path) is not ".git" and not "build")
            .Take(300)
            .Select(path => new
            {
                path = Path.GetRelativePath(root, path),
                directory = Directory.Exists(path)
            })
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ToolResult(
            true,
            $"Listed {entries.Length} project entries.",
            string.Join('\n', entries.Select(entry => $"{(entry.directory ? "d" : "f")} {entry.path}")),
            entries));
    }
}

internal sealed class FilesReadTool : IEllaTool
{
    public ToolDefinition Definition { get; } = new(
        "files.read",
        "Read one UTF-8 text file inside the selected workspace.",
        ToolRisk.ReadOnly,
        "files.read",
        new
        {
            type = "object",
            required = new[] { "path" },
            properties = new { path = new { type = "string" } }
        });

    public async Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        var path = WorkspacePolicy.ResolvePath(
            context.WorkspaceRoot, ToolJson.RequiredString(parameters, "path"));
        if (!File.Exists(path))
        {
            throw new BackendUnavailableException("file_not_found", "The requested project file does not exist.");
        }
        if (new FileInfo(path).Length > 1_048_576)
        {
            throw new BackendUnavailableException("file_too_large", "Ella only reads text files up to 1 MiB.");
        }
        var content = await File.ReadAllTextAsync(path, cancellationToken);
        if (content.Contains('\0'))
        {
            throw new BackendUnavailableException("binary_file", "Ella will not display this binary file as text.");
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        return new ToolResult(true, $"Read {Path.GetFileName(path)}.", content,
            new { path = Path.GetRelativePath(context.WorkspaceRoot, path), sha256 = hash });
    }
}

internal sealed class FilesWriteTool : IEllaTool
{
    public ToolDefinition Definition { get; } = new(
        "files.write",
        "Write a complete UTF-8 file after creating a rollback snapshot.",
        ToolRisk.SafeWrite,
        "files.write",
        new
        {
            type = "object",
            required = new[] { "path", "content" },
            properties = new
            {
                path = new { type = "string" },
                content = new { type = "string" },
                expectedSha256 = new { type = "string" }
            }
        });

    public async Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        var relative = ToolJson.RequiredString(parameters, "path");
        var path = WorkspacePolicy.ResolvePath(context.WorkspaceRoot, relative, mayCreate: true);
        var content = ToolJson.RequiredString(parameters, "content", allowEmpty: true);
        var expected = ToolJson.OptionalString(parameters, "expectedSha256");
        if (File.Exists(path) && expected is not null)
        {
            await using var current = File.OpenRead(path);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(current, cancellationToken));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new BackendUnavailableException(
                    "file_changed", "The file changed after it was inspected; generate a new diff first.");
            }
        }

        Directory.CreateDirectory(context.SnapshotRoot);
        var snapshotId = Guid.NewGuid().ToString("N");
        var snapshotPath = Path.Combine(context.SnapshotRoot, snapshotId + ".bak");
        var existed = File.Exists(path);
        if (existed)
        {
            File.Copy(path, snapshotPath, overwrite: false);
        }
        var metadata = JsonSerializer.Serialize(new
        {
            path,
            existed,
            snapshotPath = existed ? snapshotPath : null
        }, Protocol.JsonOptions);
        await File.WriteAllTextAsync(
            Path.Combine(context.SnapshotRoot, snapshotId + ".json"), metadata, cancellationToken);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".ella-{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temporary, content, new UTF8Encoding(false), cancellationToken);
        File.Move(temporary, path, overwrite: true);
        return new ToolResult(true, $"Wrote {relative}; rollback snapshot {snapshotId} is available.",
            string.Empty, new { path = relative, snapshotId });
    }
}

internal sealed class RollbackSnapshotTool : IEllaTool
{
    public ToolDefinition Definition { get; } = new(
        "project.rollback",
        "Restore one file snapshot created by Ella.",
        ToolRisk.Destructive,
        "files.write",
        new
        {
            type = "object",
            required = new[] { "snapshotId" },
            properties = new { snapshotId = new { type = "string" } }
        });

    public async Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        var snapshotId = ToolJson.RequiredString(parameters, "snapshotId");
        if (snapshotId.Length != 32 || snapshotId.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new BackendUnavailableException("invalid_snapshot", "The snapshot identifier is invalid.");
        }
        var metadataPath = Path.Combine(context.SnapshotRoot, snapshotId + ".json");
        if (!File.Exists(metadataPath))
        {
            throw new BackendUnavailableException("snapshot_not_found", "The rollback snapshot no longer exists.");
        }
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(metadataPath, cancellationToken));
        var target = document.RootElement.GetProperty("path").GetString()!;
        _ = WorkspacePolicy.ResolvePath(context.WorkspaceRoot,
            Path.GetRelativePath(context.WorkspaceRoot, target), mayCreate: true);
        var existed = document.RootElement.GetProperty("existed").GetBoolean();
        if (existed)
        {
            var snapshot = document.RootElement.GetProperty("snapshotPath").GetString()!;
            File.Copy(snapshot, target, overwrite: true);
        }
        else if (File.Exists(target))
        {
            File.Delete(target);
        }
        return new ToolResult(true, "Rollback completed.", string.Empty,
            new { path = Path.GetRelativePath(context.WorkspaceRoot, target), snapshotId });
    }
}

internal sealed class ProjectCommandTool(
    string name,
    string description,
    string permission,
    ToolRisk risk,
    string executable,
    IReadOnlyList<string> arguments) : IEllaTool
{
    public ToolDefinition Definition { get; } = new(
        name,
        description,
        risk,
        permission,
        new { type = "object", additionalProperties = false });

    public async Task<ToolResult> ExecuteAsync(
        JsonElement parameters,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        _ = parameters;
        var root = WorkspacePolicy.ValidateRoot(context.WorkspaceRoot);
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var process = Process.Start(startInfo)
            ?? throw new BackendUnavailableException("tool_start_failed", $"Could not start {executable}.");
        var standardOutput = ReadTailAsync(process.StandardOutput, cancellationToken);
        var standardError = ReadTailAsync(process.StandardError, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            throw;
        }
        var combined = $"{await standardOutput}\n{await standardError}".Trim();
        return new ToolResult(
            process.ExitCode == 0,
            $"{name} exited with code {process.ExitCode}.",
            combined,
            new { exitCode = process.ExitCode });
    }

    private static async Task<string> ReadTailAsync(
        StreamReader reader, CancellationToken cancellationToken)
    {
        const int maxChars = 65_536;
        var tail = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > maxChars * 2)
                tail.Remove(0, tail.Length - maxChars);
        }
        if (tail.Length > maxChars)
            tail.Remove(0, tail.Length - maxChars);
        return tail.ToString();
    }
}

internal static class ToolJson
{
    public static string RequiredString(JsonElement parameters, string name, bool allowEmpty = false)
    {
        var value = OptionalString(parameters, name);
        if (value is null || (!allowEmpty && string.IsNullOrWhiteSpace(value)))
        {
            throw new BackendUnavailableException(
                "invalid_tool_parameters", $"Tool parameter '{name}' is required.");
        }
        return value;
    }

    public static string? OptionalString(JsonElement parameters, string name) =>
        parameters.ValueKind == JsonValueKind.Object &&
        parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

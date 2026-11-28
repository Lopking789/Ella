using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ella.Brain;

internal sealed record MemoryStats(long Conversations, long Messages, long LocalOnlyMessages);
internal sealed record ConversationSummary(
    string Id, string Title, string WorkspaceId, string Mode, string ProfileId,
    bool LocalOnly, long UpdatedAtMs);
internal sealed record StoredConversation(
    ConversationSummary Summary, IReadOnlyList<ConversationTurn> Messages,
    IReadOnlyList<ConversationArtifact> Artifacts);
internal sealed record ConversationArtifact(
    long Id, string Kind, string Title, string PayloadJson, long CreatedAtMs);
internal sealed record EllaWorkspace(string Id, string Name, string Path, long UpdatedAtMs);
internal sealed record EllaMemory(long Id, string Content, string ProjectPath, bool LocalOnly,
    long CreatedAtMs);

[SupportedOSPlatform("linux")]
internal sealed class SqliteMemoryStore : IDisposable
{
    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private static readonly IntPtr SqliteTransient = new(-1);
    private IntPtr _database;

    public SqliteMemoryStore(string path)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        if (Sqlite3.OpenV2(fullPath, out _database, 0x00000002 | 0x00000004, null) != SqliteOk)
        {
            throw new InvalidOperationException("Could not open Ella's SQLite memory database.");
        }
        Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
        Execute("""
            CREATE TABLE IF NOT EXISTS conversations (
                id TEXT PRIMARY KEY,
                mode TEXT NOT NULL,
                profile_id TEXT NOT NULL,
                local_only INTEGER NOT NULL CHECK(local_only IN (0, 1)),
                created_at_ms INTEGER NOT NULL,
                updated_at_ms INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
                message_id TEXT NOT NULL,
                role TEXT NOT NULL CHECK(role IN ('user', 'assistant', 'system')),
                content TEXT NOT NULL,
                mode TEXT NOT NULL,
                local_only INTEGER NOT NULL CHECK(local_only IN (0, 1)),
                created_at_ms INTEGER NOT NULL,
                UNIQUE(conversation_id, message_id, role)
            );
            CREATE TABLE IF NOT EXISTS preferences (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL,
                updated_at_ms INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS memories (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                content TEXT NOT NULL,
                project_path TEXT,
                local_only INTEGER NOT NULL CHECK(local_only IN (0, 1)),
                created_at_ms INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS tool_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                conversation_id TEXT,
                tool_name TEXT NOT NULL,
                risk_level TEXT NOT NULL,
                request_json TEXT NOT NULL,
                result_json TEXT,
                approved INTEGER NOT NULL CHECK(approved IN (0, 1)),
                created_at_ms INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS model_state (
                conversation_id TEXT NOT NULL,
                backend_id TEXT NOT NULL,
                state_json TEXT NOT NULL,
                local_only INTEGER NOT NULL CHECK(local_only IN (0, 1)),
                updated_at_ms INTEGER NOT NULL,
                PRIMARY KEY(conversation_id, backend_id)
            );
            CREATE TABLE IF NOT EXISTS workspaces (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                path TEXT NOT NULL UNIQUE,
                created_at_ms INTEGER NOT NULL,
                updated_at_ms INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS conversation_titles (
                conversation_id TEXT PRIMARY KEY REFERENCES conversations(id) ON DELETE CASCADE,
                title TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS conversation_workspaces (
                conversation_id TEXT PRIMARY KEY REFERENCES conversations(id) ON DELETE CASCADE,
                workspace_id TEXT NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS conversation_artifacts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
                kind TEXT NOT NULL,
                title TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                created_at_ms INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS messages_conversation_order
                ON messages(conversation_id, created_at_ms, id);
            CREATE INDEX IF NOT EXISTS messages_conversation_id_order
                ON messages(conversation_id, id);
            CREATE INDEX IF NOT EXISTS artifacts_conversation_order
                ON conversation_artifacts(conversation_id, created_at_ms, id);
            """);
        File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public void EnsureConversation(
        string conversationId,
        string mode,
        string profileId,
        bool localOnly)
    {
        var existingLocalOnly = GetConversationLocalOnly(conversationId);
        if (existingLocalOnly && !localOnly)
        {
            throw new BackendUnavailableException(
                "local_only_boundary",
                "This conversation is marked LOCAL ONLY and cannot be sent to a cloud brain.");
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var statement = Prepare("""
            INSERT INTO conversations(id, mode, profile_id, local_only, created_at_ms, updated_at_ms)
            VALUES(?1, ?2, ?3, ?4, ?5, ?5)
            ON CONFLICT(id) DO UPDATE SET
                mode=excluded.mode,
                profile_id=excluded.profile_id,
                local_only=MAX(conversations.local_only, excluded.local_only),
                updated_at_ms=excluded.updated_at_ms;
            """);
        statement.Bind(1, conversationId);
        statement.Bind(2, mode);
        statement.Bind(3, profileId);
        statement.Bind(4, localOnly ? 1L : 0L);
        statement.Bind(5, now);
        statement.StepDone();
    }

    public void AddMessage(
        string conversationId,
        string messageId,
        string role,
        string content,
        string mode,
        bool localOnly)
    {
        using var statement = Prepare("""
            INSERT OR IGNORE INTO messages(
                conversation_id, message_id, role, content, mode, local_only, created_at_ms)
            VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7);
            """);
        statement.Bind(1, conversationId);
        statement.Bind(2, messageId);
        statement.Bind(3, role);
        statement.Bind(4, content);
        statement.Bind(5, mode);
        statement.Bind(6, localOnly ? 1L : 0L);
        statement.Bind(7, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        statement.StepDone();
    }

    public IReadOnlyList<ConversationTurn> GetPromptHistory(
        string conversationId,
        bool targetIsLocal,
        int limit = 24)
    {
        var sql = targetIsLocal
            ? "SELECT role, content FROM messages WHERE conversation_id=?1 ORDER BY id DESC LIMIT ?2;"
            : "SELECT role, content FROM messages WHERE conversation_id=?1 AND local_only=0 ORDER BY id DESC LIMIT ?2;";
        using var statement = Prepare(sql);
        statement.Bind(1, conversationId);
        statement.Bind(2, (long)Math.Clamp(limit, 1, 100));
        var reverse = new List<ConversationTurn>();
        while (statement.Step() == SqliteRow)
        {
            reverse.Add(new ConversationTurn(statement.Text(0), statement.Text(1)));
        }
        reverse.Reverse();
        return reverse;
    }

    public MemoryStats GetStats()
    {
        using var statement = Prepare("""
            SELECT
                (SELECT COUNT(*) FROM conversations),
                (SELECT COUNT(*) FROM messages),
                (SELECT COUNT(*) FROM messages WHERE local_only=1);
            """);
        if (statement.Step() != SqliteRow)
        {
            return new MemoryStats(0, 0, 0);
        }
        return new MemoryStats(statement.Int64(0), statement.Int64(1), statement.Int64(2));
    }

    public IReadOnlyList<ConversationSummary> ListConversations(int limit = 100)
    {
        using var statement = Prepare("""
            SELECT c.id,
                   COALESCE(t.title,
                       (SELECT substr(m.content, 1, 80) FROM messages m
                        WHERE m.conversation_id=c.id AND m.role='user' ORDER BY m.id LIMIT 1),
                       'New conversation'),
                   COALESCE(cw.workspace_id, ''), c.mode, c.profile_id, c.local_only,
                   c.updated_at_ms
            FROM conversations c
            LEFT JOIN conversation_titles t ON t.conversation_id=c.id
            LEFT JOIN conversation_workspaces cw ON cw.conversation_id=c.id
            ORDER BY c.updated_at_ms DESC LIMIT ?1;
            """);
        statement.Bind(1, (long)Math.Clamp(limit, 1, 500));
        var result = new List<ConversationSummary>();
        while (statement.Step() == SqliteRow)
        {
            result.Add(new ConversationSummary(
                statement.Text(0), statement.Text(1), statement.Text(2), statement.Text(3),
                statement.Text(4), statement.Int64(5) != 0, statement.Int64(6)));
        }
        return result;
    }

    public StoredConversation? GetConversation(string conversationId)
    {
        using var summaryStatement = Prepare("""
            SELECT c.id, COALESCE(t.title, 'New conversation'),
                   COALESCE(cw.workspace_id, ''), c.mode, c.profile_id, c.local_only,
                   c.updated_at_ms
            FROM conversations c
            LEFT JOIN conversation_titles t ON t.conversation_id=c.id
            LEFT JOIN conversation_workspaces cw ON cw.conversation_id=c.id
            WHERE c.id=?1;
            """);
        summaryStatement.Bind(1, conversationId);
        if (summaryStatement.Step() != SqliteRow)
        {
            return null;
        }
        var summary = new ConversationSummary(
            summaryStatement.Text(0), summaryStatement.Text(1), summaryStatement.Text(2),
            summaryStatement.Text(3), summaryStatement.Text(4),
            summaryStatement.Int64(5) != 0, summaryStatement.Int64(6));
        using var statement = Prepare("""
            SELECT role, content FROM messages WHERE conversation_id=?1 ORDER BY id;
            """);
        statement.Bind(1, conversationId);
        var messages = new List<ConversationTurn>();
        while (statement.Step() == SqliteRow)
        {
            messages.Add(new ConversationTurn(statement.Text(0), statement.Text(1)));
        }
        using var artifactStatement = Prepare("""
            SELECT id, kind, title, payload_json, created_at_ms
            FROM conversation_artifacts WHERE conversation_id=?1 ORDER BY created_at_ms, id;
            """);
        artifactStatement.Bind(1, conversationId);
        var artifacts = new List<ConversationArtifact>();
        while (artifactStatement.Step() == SqliteRow)
        {
            artifacts.Add(new ConversationArtifact(
                artifactStatement.Int64(0), artifactStatement.Text(1),
                artifactStatement.Text(2), artifactStatement.Text(3),
                artifactStatement.Int64(4)));
        }
        return new StoredConversation(summary, messages, artifacts);
    }

    public void AddConversationArtifact(
        string conversationId,
        string kind,
        string title,
        string payloadJson)
    {
        using var statement = Prepare("""
            INSERT INTO conversation_artifacts(
                conversation_id, kind, title, payload_json, created_at_ms)
            VALUES(?1, ?2, ?3, ?4, ?5);
            """);
        statement.Bind(1, conversationId);
        statement.Bind(2, kind);
        statement.Bind(3, title);
        statement.Bind(4, payloadJson);
        statement.Bind(5, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        statement.StepDone();
    }

    public void SetConversationTitle(string conversationId, string title, bool onlyIfMissing = false)
    {
        title = title.Trim();
        if (title.Length > 80)
        {
            title = title[..77] + "...";
        }
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "New conversation";
        }
        using var statement = Prepare(onlyIfMissing
            ? "INSERT OR IGNORE INTO conversation_titles(conversation_id, title) VALUES(?1, ?2);"
            : """
              INSERT INTO conversation_titles(conversation_id, title) VALUES(?1, ?2)
              ON CONFLICT(conversation_id) DO UPDATE SET title=excluded.title;
              """);
        statement.Bind(1, conversationId);
        statement.Bind(2, title);
        statement.StepDone();
    }

    public void DeleteConversation(string conversationId)
    {
        using var statement = Prepare("DELETE FROM conversations WHERE id=?1;");
        statement.Bind(1, conversationId);
        statement.StepDone();
    }

    public EllaWorkspace SaveWorkspace(string path, string? requestedName = null)
    {
        path = Path.GetFullPath(path);
        var name = string.IsNullOrWhiteSpace(requestedName)
            ? new DirectoryInfo(path).Name
            : requestedName.Trim();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(path))).ToLowerInvariant()[..16];
        using var statement = Prepare("""
            INSERT INTO workspaces(id, name, path, created_at_ms, updated_at_ms)
            VALUES(?1, ?2, ?3, ?4, ?4)
            ON CONFLICT(path) DO UPDATE SET name=excluded.name, updated_at_ms=excluded.updated_at_ms;
            """);
        statement.Bind(1, id);
        statement.Bind(2, name);
        statement.Bind(3, path);
        statement.Bind(4, now);
        statement.StepDone();
        return new EllaWorkspace(id, name, path, now);
    }

    public IReadOnlyList<EllaWorkspace> ListWorkspaces()
    {
        using var statement = Prepare(
            "SELECT id, name, path, updated_at_ms FROM workspaces ORDER BY updated_at_ms DESC;");
        var result = new List<EllaWorkspace>();
        while (statement.Step() == SqliteRow)
        {
            result.Add(new EllaWorkspace(
                statement.Text(0), statement.Text(1), statement.Text(2), statement.Int64(3)));
        }
        return result;
    }

    public void SetConversationWorkspace(string conversationId, string workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
        {
            using var remove = Prepare(
                "DELETE FROM conversation_workspaces WHERE conversation_id=?1;");
            remove.Bind(1, conversationId);
            remove.StepDone();
            return;
        }
        using var statement = Prepare("""
            INSERT INTO conversation_workspaces(conversation_id, workspace_id) VALUES(?1, ?2)
            ON CONFLICT(conversation_id) DO UPDATE SET workspace_id=excluded.workspace_id;
            """);
        statement.Bind(1, conversationId);
        statement.Bind(2, workspaceId);
        statement.StepDone();
    }

    public IReadOnlyList<EllaMemory> ListMemories()
    {
        using var statement = Prepare("""
            SELECT id, content, COALESCE(project_path, ''), local_only, created_at_ms
            FROM memories ORDER BY created_at_ms DESC;
            """);
        var result = new List<EllaMemory>();
        while (statement.Step() == SqliteRow)
        {
            result.Add(new EllaMemory(statement.Int64(0), statement.Text(1), statement.Text(2),
                statement.Int64(3) != 0, statement.Int64(4)));
        }
        return result;
    }

    public EllaMemory AddMemory(string content, string projectPath, bool localOnly)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var statement = Prepare("""
            INSERT INTO memories(content, project_path, local_only, created_at_ms)
            VALUES(?1, ?2, ?3, ?4);
            """);
        statement.Bind(1, content.Trim());
        statement.Bind(2, projectPath);
        statement.Bind(3, localOnly ? 1L : 0L);
        statement.Bind(4, now);
        statement.StepDone();
        return ListMemories().First();
    }

    public void DeleteMemory(long id)
    {
        using var statement = Prepare("DELETE FROM memories WHERE id=?1;");
        statement.Bind(1, id);
        statement.StepDone();
    }

    public void AddToolHistory(
        string conversationId,
        string toolName,
        string riskLevel,
        string requestJson,
        string? resultJson,
        bool approved)
    {
        using var statement = Prepare("""
            INSERT INTO tool_history(
                conversation_id, tool_name, risk_level, request_json, result_json, approved,
                created_at_ms)
            VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7);
            """);
        statement.Bind(1, conversationId);
        statement.Bind(2, toolName);
        statement.Bind(3, riskLevel);
        statement.Bind(4, requestJson);
        statement.Bind(5, resultJson ?? string.Empty);
        statement.Bind(6, approved ? 1L : 0L);
        statement.Bind(7, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        statement.StepDone();
    }

    internal bool GetConversationLocalOnly(string conversationId)
    {
        using var statement = Prepare("SELECT local_only FROM conversations WHERE id=?1;");
        statement.Bind(1, conversationId);
        return statement.Step() == SqliteRow && statement.Int64(0) != 0;
    }

    private void Execute(string sql)
    {
        var result = Sqlite3.Exec(_database, sql, IntPtr.Zero, IntPtr.Zero, out var error);
        if (result == SqliteOk)
        {
            return;
        }
        var message = error == IntPtr.Zero ? "unknown SQLite error" : Marshal.PtrToStringUTF8(error);
        if (error != IntPtr.Zero)
        {
            Sqlite3.Free(error);
        }
        throw new InvalidOperationException(message);
    }

    private Statement Prepare(string sql)
    {
        var result = Sqlite3.PrepareV2(_database, sql, -1, out var statement, IntPtr.Zero);
        if (result != SqliteOk)
        {
            throw new InvalidOperationException(Sqlite3.ErrorMessage(_database));
        }
        return new Statement(statement, _database);
    }

    public void Dispose()
    {
        if (_database != IntPtr.Zero)
        {
            _ = Sqlite3.CloseV2(_database);
            _database = IntPtr.Zero;
        }
    }

    private sealed class Statement(IntPtr handle, IntPtr database) : IDisposable
    {
        private IntPtr _handle = handle;

        public void Bind(int index, string value) => Check(
            Sqlite3.BindText(_handle, index, value, -1, SqliteTransient));

        public void Bind(int index, long value) => Check(Sqlite3.BindInt64(_handle, index, value));

        public int Step() => Sqlite3.Step(_handle);

        public void StepDone()
        {
            if (Step() != SqliteDone)
            {
                throw new InvalidOperationException(Sqlite3.ErrorMessage(database));
            }
        }

        public string Text(int column)
        {
            var pointer = Sqlite3.ColumnText(_handle, column);
            return pointer == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(pointer) ?? string.Empty;
        }

        public long Int64(int column) => Sqlite3.ColumnInt64(_handle, column);

        private void Check(int result)
        {
            if (result != SqliteOk)
            {
                throw new InvalidOperationException(Sqlite3.ErrorMessage(database));
            }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                _ = Sqlite3.Finalize(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }

    private static class Sqlite3
    {
        [DllImport("sqlite3", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl,
            CharSet = CharSet.Ansi)]
        internal static extern int OpenV2(string fileName, out IntPtr database, int flags, string? vfs);

        [DllImport("sqlite3", EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int CloseV2(IntPtr database);

        [DllImport("sqlite3", EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl,
            CharSet = CharSet.Ansi)]
        internal static extern int Exec(
            IntPtr database,
            string sql,
            IntPtr callback,
            IntPtr callbackArgument,
            out IntPtr errorMessage);

        [DllImport("sqlite3", EntryPoint = "sqlite3_free", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Free(IntPtr pointer);

        [DllImport("sqlite3", EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl,
            CharSet = CharSet.Ansi)]
        internal static extern int PrepareV2(
            IntPtr database,
            string sql,
            int byteCount,
            out IntPtr statement,
            IntPtr remainingSql);

        [DllImport("sqlite3", EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl,
            CharSet = CharSet.Ansi)]
        internal static extern int BindText(
            IntPtr statement,
            int index,
            string value,
            int byteCount,
            IntPtr destructor);

        [DllImport("sqlite3", EntryPoint = "sqlite3_bind_int64", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BindInt64(IntPtr statement, int index, long value);

        [DllImport("sqlite3", EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Step(IntPtr statement);

        [DllImport("sqlite3", EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr ColumnText(IntPtr statement, int column);

        [DllImport("sqlite3", EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.Cdecl)]
        internal static extern long ColumnInt64(IntPtr statement, int column);

        [DllImport("sqlite3", EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Finalize(IntPtr statement);

        [DllImport("sqlite3", EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ErrorMessagePointer(IntPtr database);

        internal static string ErrorMessage(IntPtr database) =>
            Marshal.PtrToStringUTF8(ErrorMessagePointer(database)) ?? "unknown SQLite error";
    }
}

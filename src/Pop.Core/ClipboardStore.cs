using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Pop.Core;

/// 剪贴板内容的种类，存进数据库时用小写名字
public enum ClipboardKind
{
    Text,
    Image,
    Files,
}

/// 剪贴板历史里的一条记录
public sealed record ClipboardItem
{
    public long Id { get; init; }
    public ClipboardKind Kind { get; init; }

    /// 文字内容；文件是每行一个完整路径；图片为空
    public string Text { get; init; } = "";

    /// 图片文件名（在 Images 文件夹里）
    public string? ImageName { get; init; }

    /// 复制时前台程序的名字
    public string? SourceApp { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// 最后一次复制或粘贴的时间，列表按它排序
    public DateTimeOffset UsedAt { get; init; }

    public bool Pinned { get; init; }
    public long ByteSize { get; init; }

    /// 图片里识别出的文字（搜索时一起找）；还没识别过是 null，识别过但没有文字是空字符串
    public string? RecognizedText { get; init; }

    /// 文件记录里的完整路径，其他种类为空
    public IReadOnlyList<string> FilePaths =>
        Kind == ClipboardKind.Files
            ? Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : [];
}

/// 列表只保留要显示的字段，选中后按 ID 取完整正文。预览永远不能作为粘贴内容。
public sealed record ClipboardPreview(long Id, ClipboardKind Kind, string Title, string? ToolTip, int TextLength,
    string? ImagePath, string? SourceApp, DateTimeOffset UsedAt, bool Pinned);

/// 一次复制的内容，还没写进数据库。图片是 PNG 数据
public sealed record ClipboardCapture(ClipboardKind Kind, string Text, byte[]? ImagePng = null, string? SourceApp = null)
{
    /// 复制了一组文件：每行一个完整路径
    public static ClipboardCapture Files(IEnumerable<string> paths, string? sourceApp = null) =>
        new(ClipboardKind.Files, string.Join('\n', paths), null, sourceApp);

    /// 复制了一张图片（PNG 数据）
    public static ClipboardCapture Image(byte[] png, string? sourceApp = null) =>
        new(ClipboardKind.Image, "", png, sourceApp);

    /// 去重用：内容相同的复制只保留一条
    public string Hash => Kind switch
    {
        ClipboardKind.Image => "image:" + Sha256(ImagePng ?? []),
        ClipboardKind.Files => "files:" + Sha256(Text),
        _ => "text:" + Sha256(Text),
    };

    public long ByteSize => Kind == ClipboardKind.Image ? ImagePng?.Length ?? 0 : Encoding.UTF8.GetByteCount(Text);

    private static string Sha256(byte[] data) => Digests.Hex(SHA256.HashData(data));

    // 常见短文本直接在栈上编码；长文本分块，避免为每次复制分配整段 UTF-8 字节数组。
    // Encoder 保留跨块的代理项状态，摘要与整段 Encoding.UTF8.GetBytes 的结果一致。
    private static string Sha256(string text)
    {
        Span<byte> buffer = stackalloc byte[4096];
        if (Encoding.UTF8.TryGetBytes(text, buffer, out var written))
            return Digests.Hex(SHA256.HashData(buffer[..written]));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var encoder = Encoding.UTF8.GetEncoder();
        var remaining = text.AsSpan();
        bool complete;
        do
        {
            encoder.Convert(remaining, buffer, flush: true, out var consumed, out written, out complete);
            hash.AppendData(buffer[..written]);
            remaining = remaining[consumed..];
        } while (!complete);
        return Digests.Hex(hash.GetHashAndReset());
    }
}

/// 剪贴板历史数据库：目录下的 history.sqlite（WAL 模式），图片单独存成 PNG 放在旁边的 Images 文件夹里。
/// 只存在本机。所有操作都加锁，可以从任意线程调用。
public sealed class ClipboardStore : IDisposable
{
    private const string Columns = "id, kind, text, image_name, source_app, created_at, used_at, pinned, byte_size, recognized_text";
    private const string DamagedPrefix = "history-损坏-";

    private readonly object _gate = new();
    private SqliteConnection? _connection;

    public string Directory { get; }
    public string ImagesDirectory { get; }
    public string DatabasePath { get; }

    /// 打不开数据库时的原因；这时所有读写都不做事
    public string? OpenError { get; private set; }

    /// 仍在本机的最近一份损坏数据库，用户移走后不再提示。
    public string? DamagedCopyName
    {
        get
        {
            try
            {
                return System.IO.Directory.EnumerateFiles(Directory, DamagedPrefix + "*.sqlite")
                    .Select(Path.GetFileName).Max(StringComparer.Ordinal);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// 默认位置：%LOCALAPPDATA%\Pop\Clipboard
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pop", "Clipboard");

    public ClipboardStore(string directory)
    {
        Directory = directory;
        ImagesDirectory = Path.Combine(directory, "Images");
        DatabasePath = Path.Combine(directory, "history.sqlite");
        lock (_gate)
        {
            Open();
        }
    }

    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                return _connection is not null;
            }
        }
    }

    // 读写

    /// 记录一次复制。和已有记录内容相同时只更新时间（挪到最前面），来源为空时保留原来的。返回记录 ID，失败返回 null
    public long? Add(ClipboardCapture capture, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_connection is null)
            {
                return null;
            }
            var hash = capture.Hash;
            var time = ToSeconds(now);
            var existing = Scalar("SELECT id FROM items WHERE hash = $hash", ("$hash", hash));
            if (existing is long id)
            {
                // 旧版驱动会截断大段文字里的零字符。再次复制同一内容时按哈希找回原记录，补齐正文。
                if (capture.Text.Contains('\0'))
                    return Run("UPDATE items SET text = CAST($text AS TEXT), used_at = $used, source_app = COALESCE(CAST($source AS TEXT), source_app) WHERE id = $id",
                        ("$text", SqlText(capture.Text)), ("$used", time), ("$source", SqlText(capture.SourceApp)), ("$id", id)) ? id : null;
                return Run("UPDATE items SET used_at = $used, source_app = COALESCE(CAST($source AS TEXT), source_app) WHERE id = $id",
                    ("$used", time), ("$source", SqlText(capture.SourceApp)), ("$id", id)) ? id : null;
            }

            string? imageName = null;
            if (capture.Kind == ClipboardKind.Image)
            {
                if (capture.ImagePng is null)
                {
                    return null;
                }
                // 文件名取内容的哈希：同一张图只存一份
                imageName = hash["image:".Length..] + ".png";
            }

            try
            {
                // 图片在取得写锁后才写入，避免另一个连接把还没提交的图片当成孤立文件。
                using var transaction = imageName is null ? null : _connection.BeginTransaction();
                using var command = Command(
                    "INSERT INTO items (kind, text, image_name, hash, source_app, created_at, used_at, pinned, byte_size) " +
                    "VALUES ($kind, CAST($text AS TEXT), $image, $hash, CAST($source AS TEXT), $created, $used, 0, $size); SELECT last_insert_rowid();",
                    ("$kind", KindName(capture.Kind)), ("$text", SqlText(capture.Text)), ("$image", imageName), ("$hash", hash),
                    ("$source", SqlText(capture.SourceApp)), ("$created", time), ("$used", time), ("$size", capture.ByteSize));
                command.Transaction = transaction;
                if (command.ExecuteScalar() is not long inserted) return null;
                if (imageName is not null && !WriteAtomically(Path.Combine(ImagesDirectory, imageName), capture.ImagePng!))
                    return null;
                transaction?.Commit();
                return inserted;
            }
            catch (SqliteException)
            {
                return null;
            }
        }
    }

    /// 固定的排在最前，其余按最近使用排序。search 不为空时按文字搜索，图片按里面识别出的文字搜索（英文字母不分大小写）
    public IReadOnlyList<ClipboardItem> Items(string search = "", int limit = 200, ClipboardKind? kind = null, bool pinnedOnly = false) =>
        Search(search, limit, kind, pinnedOnly, ItemFrom);

    public IReadOnlyList<ClipboardPreview> Previews(string search = "", int limit = 200, ClipboardKind? kind = null, bool pinnedOnly = false) =>
        Search(search, limit, kind, pinnedOnly, PreviewFrom);

    // 驱动对较长的字符串使用以零结束的绑定方式。含零字符时显式传入 UTF-8 字节，SQL 再转回 TEXT。
    private static object? SqlText(string? text) => text?.Contains('\0') == true ? Encoding.UTF8.GetBytes(text) : text;

    private IReadOnlyList<T> Search<T>(string search, int limit, ClipboardKind? kind, bool pinnedOnly,
        Func<SqliteDataReader, T?> read) where T : class
    {
        lock (_gate)
        {
            var keyword = search.Trim();
            var sql = "SELECT " + Columns + " FROM items";
            var parameters = new List<(string, object?)>();
            var conditions = new List<string>();
            if (kind is { } selectedKind)
            {
                if (!Enum.IsDefined(selectedKind)) throw new ArgumentOutOfRangeException(nameof(kind));
                conditions.Add("kind = $kind");
                parameters.Add(("$kind", KindName(selectedKind)));
            }
            if (pinnedOnly) conditions.Add("pinned = 1");
            if (_connection is null || limit <= 0) return [];
            var term = ClipboardSearch.Create(keyword);
            if (term is null && keyword.Length > 0)
            {
                // 超长查询仍交给 SQLite，避免按用户输入大小分配栈空间。instr 不会被零字符截断。
                conditions.Add(keyword.Any(char.IsAsciiLetter)
                    ? "(instr(lower(text), lower(CAST($keyword AS TEXT))) > 0 OR instr(lower(recognized_text), lower(CAST($keyword AS TEXT))) > 0)"
                    : "(instr(text, CAST($keyword AS TEXT)) > 0 OR instr(recognized_text, CAST($keyword AS TEXT)) > 0)");
                parameters.Add(("$keyword", SqlText(keyword)));
            }
            if (conditions.Count > 0) sql += " WHERE " + string.Join(" AND ", conditions);
            if (term is null)
            {
                sql += " ORDER BY pinned DESC, used_at DESC LIMIT $limit";
                parameters.Add(("$limit", limit));
            }
            else sql += " ORDER BY pinned DESC, used_at DESC";
            return Read(sql, read, [.. parameters], term, limit).OfType<T>().ToList();
        }
    }

    // sqlite3_column_blob 提供当前行的完整 UTF-8 字节。只在移到下一行前读取，不复制整段文本或 OCR。
    private ClipboardPreview? PreviewFrom(SqliteDataReader reader)
    {
        if (ParseKind(reader.GetString(1)) is not { } kind) return null;
        var bytes = SQLitePCL.raw.sqlite3_column_blob(reader.Handle!, kind == ClipboardKind.Image ? 9 : 2);
        var length = kind == ClipboardKind.Text ? Encoding.UTF8.GetCharCount(bytes) : 0;
        string title;
        string? toolTip = null;
        if (kind == ClipboardKind.Files)
        {
            title = FilePreview(bytes);
        }
        else
        {
            int limit = kind == ClipboardKind.Image ? 80 : 120;
            var prefix = SingleLinePrefix(bytes, kind == ClipboardKind.Text ? 600 : limit);
            title = kind == ClipboardKind.Image && prefix.Length == 0 ? "图片" : TextPreview.Truncate(prefix, limit);
            if (length > 60) toolTip = TextPreview.Truncate(prefix, 600);
        }
        return new(reader.GetInt64(0), kind, title, toolTip, length,
            reader.IsDBNull(3) ? null : SafeImagePath(reader.GetString(3)), reader.IsDBNull(4) ? null : reader.GetString(4),
            FromSeconds(reader.GetDouble(6)), reader.GetInt64(7) != 0);
    }

    // 与 TextPreview.SingleLine 一致，跳过开头空白，连续换行和制表符折叠成一个空格。
    // 多保留一个完整码点，让截断逻辑识别组合字符、emoji 和后续的省略号。
    private static string SingleLinePrefix(ReadOnlySpan<byte> bytes, int limit)
    {
        Span<char> output = stackalloc char[limit + 2];
        int written = 0, end = 0;
        bool delimiter = false;
        while (!bytes.IsEmpty)
        {
            Rune.DecodeFromUtf8(bytes, out var rune, out int consumed);
            bytes = bytes[consumed..];
            var separator = rune.Value is '\r' or '\n' or '\t';
            if (separator && delimiter) continue;
            delimiter = separator;
            bool white = Rune.IsWhiteSpace(rune);
            if (written == 0 && white) continue;
            if (written <= limit)
            {
                if (separator) output[written++] = ' ';
                else written += rune.EncodeToUtf16(output[written..]);
            }
            if (white) continue;
            end = written;
            if (end > limit) break;
        }
        return output[..end].ToString();
    }

    private static string FilePreview(ReadOnlySpan<byte> bytes)
    {
        int count = 0;
        var names = new List<string>(3);
        while (!bytes.IsEmpty)
        {
            int next = bytes.IndexOf((byte)'\n');
            var path = next < 0 ? bytes : bytes[..next];
            if (!path.IsEmpty && ++count <= 3)
            {
                path = path.TrimEnd((byte)'\\');
                int slash = path.LastIndexOfAny((byte)'\\', (byte)'/');
                names.Add(Encoding.UTF8.GetString(path[(slash + 1)..]));
            }
            if (next < 0) break;
            bytes = bytes[(next + 1)..];
        }
        return TextPreview.Truncate(count == 1 ? names[0] : $"{count} 个文件：{string.Join("、", names)}", 120);
    }

    public ClipboardItem? Item(long id)
    {
        lock (_gate)
        {
            return Query("SELECT " + Columns + " FROM items WHERE id = $id", ("$id", id)).FirstOrDefault();
        }
    }

    /// 记下图片里识别出的文字；没有文字时存空字符串，下次不再识别
    public void SetRecognizedText(string text, long id)
    {
        lock (_gate)
        {
            Run("UPDATE items SET recognized_text = CAST($text AS TEXT) WHERE id = $id", ("$text", SqlText(text)), ("$id", id));
        }
    }

    /// 还没识别过文字的图片，最近用过的在前
    public IReadOnlyList<ClipboardItem> ImagesWithoutRecognizedText(int limit)
    {
        lock (_gate)
        {
            return Query("SELECT " + Columns + " FROM items WHERE kind = 'image' AND recognized_text IS NULL ORDER BY used_at DESC LIMIT $limit",
                ("$limit", Math.Max(limit, 0)));
        }
    }

    public void SetPinned(bool pinned, long id)
    {
        lock (_gate)
        {
            Run("UPDATE items SET pinned = $pinned WHERE id = $id", ("$pinned", pinned ? 1 : 0), ("$id", id));
        }
    }

    public void MarkUsed(long id, DateTimeOffset now)
    {
        lock (_gate)
        {
            Run("UPDATE items SET used_at = $used WHERE id = $id", ("$used", ToSeconds(now)), ("$id", id));
        }
    }

    public void Delete(long id)
    {
        lock (_gate)
        {
            RemoveRows("SELECT id, image_name FROM items WHERE id = $id", false, ("$id", id));
        }
    }

    /// 清空历史；keepPinned 为 true 时保留固定的记录
    public void Clear(bool keepPinned)
    {
        lock (_gate)
        {
            RemoveRows(keepPinned ? "SELECT id, image_name FROM items WHERE pinned = 0" : "SELECT id, image_name FROM items", true);
        }
    }

    /// 删除超过保存天数、或者超出条数上限的记录（固定的记录不受影响）。retentionDays 为 0 表示不按时间清理。返回删除条数
    public int Cleanup(int retentionDays, int maxItems, DateTimeOffset now)
    {
        lock (_gate)
        {
            var cutoff = retentionDays > 0 ? ToSeconds(now) - retentionDays * 86_400.0 : double.MinValue;
            return RemoveRows(
                "SELECT id, image_name FROM items WHERE pinned = 0 AND (used_at < $cutoff OR id NOT IN (" +
                "SELECT id FROM items WHERE pinned = 0 ORDER BY used_at DESC LIMIT $max))", true,
                ("$cutoff", cutoff), ("$max", Math.Max(maxItems, 0)));
        }
    }

    /// 记录条数和内容总字节数
    public (int Count, long Bytes) Statistics()
    {
        lock (_gate)
        {
            var rows = Read("SELECT COUNT(*), COALESCE(SUM(byte_size), 0) FROM items", reader => (reader.GetInt32(0), reader.GetInt64(1)), []);
            return rows.Count > 0 ? rows[0] : (0, 0);
        }
    }

    /// 图片记录对应的 PNG 文件完整路径，其他种类返回 null
    public string? ImagePath(ClipboardItem item) => item.ImageName is { } name ? SafeImagePath(name) : null;

    private string? SafeImagePath(string name) =>
        name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(['/', '\\', ':', '\0']) < 0
            ? Path.Combine(ImagesDirectory, name) : null;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_connection is null)
            {
                return;
            }
            // 关掉连接并清空连接池，数据库文件不再被占用，目录可以删除
            SqliteConnection.ClearPool(_connection);
            _connection.Dispose();
            _connection = null;
        }
    }

    /// 转义 LIKE 里的通配符，转义字符是反斜杠
    public static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    // SQLite

    private void Open()
    {
        try
        {
            System.IO.Directory.CreateDirectory(ImagesDirectory);
            try
            {
                _connection = Connect();
            }
            // 只有 SQLite 明确认为文件损坏或不是数据库时才另存。忙碌、权限不足、磁盘故障都保留原状。
            catch (SqliteException error) when (error.SqliteErrorCode is SQLitePCL.raw.SQLITE_CORRUPT or SQLitePCL.raw.SQLITE_NOTADB)
            {
                MoveDamagedFilesAside();
                System.IO.Directory.CreateDirectory(ImagesDirectory);
                _connection = Connect();
            }
            InitializeSchema();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            OpenError = error.Message;
            _connection?.Dispose();
            _connection = null;
        }
    }

    private SqliteConnection Connect()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // 剪贴板在界面线程上使用，数据库被占用时不能等待默认的 30 秒。
            DefaultTimeout = 1,
            Pooling = false,
        };
        // 读写模式可能先清除 WAL 再报 NOTADB，普通只读模式也会重建共享内存索引。
        // 文件头异常时让 SQLite 在不触碰日志的情况下确认损坏，正常文件仍需连同 WAL 一起读。
        if (File.Exists(DatabasePath) && (File.Exists(DatabasePath + "-wal") || File.Exists(DatabasePath + "-shm")))
        {
            var probeSettings = new SqliteConnectionStringBuilder(builder.ToString()) { Mode = SqliteOpenMode.ReadOnly };
            Span<byte> header = stackalloc byte[16];
            using (var file = File.Open(DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length
                    || !header.SequenceEqual("SQLite format 3\0"u8))
                    probeSettings.DataSource = new Uri(Path.GetFullPath(DatabasePath)).AbsoluteUri + "?immutable=1";
            }
            using var probe = new SqliteConnection(probeSettings.ToString());
            probe.Open();
            using var check = probe.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            check.ExecuteScalar();
        }
        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            // Open 本身不一定读到数据库内容。检查时让异常传回，不能当作没有记录。
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            command.ExecuteScalar();
            command.CommandText = "PRAGMA journal_mode = WAL";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void InitializeSchema()
    {
        using var command = _connection!.CreateCommand();
        // 删除的内容用零覆盖，避免留在空闲页里。
        command.CommandText = "PRAGMA synchronous = NORMAL; PRAGMA secure_delete = ON;";
        command.ExecuteNonQuery();
        using var transaction = _connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS items (" +
            "id INTEGER PRIMARY KEY AUTOINCREMENT, " +
            "kind TEXT NOT NULL, " +
            "text TEXT NOT NULL DEFAULT '', " +
            "image_name TEXT, " +
            "hash TEXT NOT NULL UNIQUE, " +
            "source_app TEXT, " +
            "created_at REAL NOT NULL, " +
            "used_at REAL NOT NULL, " +
            "pinned INTEGER NOT NULL DEFAULT 0, " +
            "byte_size INTEGER NOT NULL DEFAULT 0, " +
            "recognized_text TEXT); " +
            "CREATE INDEX IF NOT EXISTS items_order ON items (pinned DESC, used_at DESC);";
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA user_version";
        if (command.ExecuteScalar() is long version && version < 2)
        {
            // 兼容旧版迁移在加列后、写入版本号前被中断的情况。
            command.CommandText = "SELECT count(*) FROM pragma_table_info('items') WHERE name = 'recognized_text'";
            if (command.ExecuteScalar() is 0L)
            {
                command.CommandText = "ALTER TABLE items ADD COLUMN recognized_text TEXT";
                command.ExecuteNonQuery();
            }
            command.CommandText = "PRAGMA user_version = 2";
            command.ExecuteNonQuery();
        }
        // 列不齐时停止，避免下一步自动清理把读不到记录的图片当成孤立文件。
        command.CommandText = "SELECT " + Columns + ", hash FROM items LIMIT 0";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private void MoveDamagedFilesAside()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        var backup = Path.Combine(Directory, DamagedPrefix + stamp + ".sqlite");
        var images = Path.Combine(Directory, "Images-损坏-" + stamp);
        // 数据库最后移动。任何一步失败都不新建数据库，也不能用新文件覆盖旧数据。
        var moved = new Stack<(string From, string To)>();
        try
        {
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            {
                if (!Path.Exists(DatabasePath + suffix)) continue;
                File.Move(DatabasePath + suffix, backup + suffix);
                moved.Push((DatabasePath + suffix, backup + suffix));
            }
            System.IO.Directory.Move(ImagesDirectory, images);
            moved.Push((ImagesDirectory, images));
            File.Move(DatabasePath, backup);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            while (moved.TryPop(out var pair))
            {
                try
                {
                    if (pair.From == ImagesDirectory) System.IO.Directory.Move(pair.To, pair.From);
                    else File.Move(pair.To, pair.From);
                }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                {
                    // 目标已被占用时保留另存的文件，继续尝试还原其余文件。
                }
            }
            throw new IOException("剪贴板历史损坏，另存失败：" + error.Message, error);
        }
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = _connection!.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return command;
    }

    /// 执行一条语句，失败返回 false。只能在锁里调用
    private bool Run(string sql, params (string Name, object? Value)[] parameters)
    {
        if (_connection is null)
        {
            return false;
        }
        try
        {
            using var command = Command(sql, parameters);
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        if (_connection is null)
        {
            return null;
        }
        try
        {
            using var command = Command(sql, parameters);
            return command.ExecuteScalar();
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    /// 逐行读出结果，失败时返回已经读到的。只能在锁里调用
    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, (string Name, object? Value)[] parameters,
        ClipboardSearch? term = null, int limit = int.MaxValue)
    {
        var results = new List<T>();
        if (_connection is null)
        {
            return results;
        }
        try
        {
            using var command = Command(sql, parameters);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                // 只在当前行的借用内存上匹配，不跨读取保留。限额按命中数算，不能提前限制候选行。
                if (term is not null && !term.Matches(SQLitePCL.raw.sqlite3_column_blob(reader.Handle!, 2))
                    && !term.Matches(SQLitePCL.raw.sqlite3_column_blob(reader.Handle!, 9))) continue;
                results.Add(row(reader));
                if (results.Count >= limit) break;
            }
        }
        catch (SqliteException)
        {
        }
        return results;
    }

    private List<ClipboardItem> Query(string sql, params (string Name, object? Value)[] parameters) =>
        Read(sql, ItemFrom, parameters).OfType<ClipboardItem>().ToList();

    /// 删除查询出来的记录和对应的图片文件，返回删除条数。只能在锁里调用
    private int RemoveRows(string sql, bool checkOrphans, params (string Name, object? Value)[] parameters)
    {
        if (_connection is null) return 0;
        var ids = new List<long>();
        var images = new List<string>();
        try
        {
            // 选择和删除共用写事务。不能沿用 Read 的部分结果，任何一行读取或删除失败都回滚。
            using var transaction = _connection.BeginTransaction();
            using (var select = Command(sql, parameters))
            {
                select.Transaction = transaction;
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    ids.Add(reader.GetInt64(0));
                    if (!reader.IsDBNull(1)) images.Add(reader.GetString(1));
                }
            }
            using var delete = Command("DELETE FROM items WHERE id = $id");
            delete.Transaction = transaction;
            var idParameter = delete.Parameters.Add("$id", SqliteType.Integer);
            foreach (var id in ids)
            {
                idParameter.Value = id;
                if (delete.ExecuteNonQuery() != 1) return 0;
            }
            transaction.Commit();
        }
        catch (SqliteException)
        {
            return 0;
        }

        // 只有成功提交后才处理文件。secure_delete 覆盖了数据库里的记录，还需把旧的 WAL 页清掉。
        if (ids.Count > 0) Run("PRAGMA wal_checkpoint(TRUNCATE)");
        if (checkOrphans || images.Count > 0) RemoveOrphanImages(checkOrphans ? null : images);
        return ids.Count;
    }

    /// 删除单条记录时只检查它的图片。批量清理时也检查意外退出遗留的图片。
    private void RemoveOrphanImages(List<string>? candidates)
    {
        try
        {
            // 持有写锁期间读取完整的引用集合，再删文件，避免误删另一个连接刚写入的图片。
            using var transaction = _connection!.BeginTransaction();
            using var command = Command("SELECT image_name FROM items WHERE image_name IS NOT NULL");
            command.Transaction = transaction;
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read()) referenced.Add(reader.GetString(0));
            }
            if ((File.GetAttributes(ImagesDirectory) & FileAttributes.ReparsePoint) != 0) return;
            var names = candidates ?? System.IO.Directory.EnumerateFiles(ImagesDirectory, "*.png")
                .Select(path => Path.GetFileName(path));
            foreach (var name in names)
            {
                if (!referenced.Contains(name) && SafeImagePath(name) is { } file) TryDelete(file);
            }
            transaction.Commit();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            // 数据库忙碌、引用读不全或文件被占用时，留到下次清理。
        }
    }

    private static bool WriteAtomically(string path, byte[] data)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static ClipboardItem? ItemFrom(SqliteDataReader reader)
    {
        if (ParseKind(reader.IsDBNull(1) ? null : reader.GetString(1)) is not { } kind)
        {
            return null;
        }
        return new ClipboardItem
        {
            Id = reader.GetInt64(0),
            Kind = kind,
            Text = reader.IsDBNull(2) ? "" : reader.GetString(2),
            ImageName = reader.IsDBNull(3) ? null : reader.GetString(3),
            SourceApp = reader.IsDBNull(4) ? null : reader.GetString(4),
            CreatedAt = FromSeconds(reader.GetDouble(5)),
            UsedAt = FromSeconds(reader.GetDouble(6)),
            Pinned = reader.GetInt64(7) != 0,
            ByteSize = reader.GetInt64(8),
            RecognizedText = reader.IsDBNull(9) ? null : reader.GetString(9),
        };
    }

    private static string KindName(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Image => "image",
        ClipboardKind.Files => "files",
        _ => "text",
    };

    private static ClipboardKind? ParseKind(string? name) => name switch
    {
        "text" => ClipboardKind.Text,
        "image" => ClipboardKind.Image,
        "files" => ClipboardKind.Files,
        _ => null,
    };

    /// 时间存成从 1970 年起的秒数（小数），精确到 100 纳秒
    private static double ToSeconds(DateTimeOffset time) =>
        (time.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond;

    private static DateTimeOffset FromSeconds(double seconds) =>
        DateTimeOffset.UnixEpoch.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond, MidpointRounding.AwayFromZero));
}

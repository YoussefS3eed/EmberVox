using System.Security.Cryptography;
using System.Text.Json;
using EmberVox.Platform.Abstractions;
using EmberVox.STT.Abstractions;
using Microsoft.Data.Sqlite;

namespace EmberVox.Storage;

public sealed record StoredDictationRecord(
    string Id,
    DateTimeOffset CreatedUtc,
    int DurationMs,
    int WordCount,
    int FillersCleaned,
    WriteLanguageMode WriteMode,
    string? DetectedLanguage,
    string ProviderId,
    string TargetAppName,
    string Transcript,
    string? RawTranscript,
    bool HasRecording,
    long RecordingSizeBytes,
    bool IsReported,
    bool UsedOfflineFallback);

public sealed record StorageStats(
    int DictationCount,
    int RecordingCount,
    long TotalEncryptedBytes,
    int ReportCount);

public sealed class EncryptedHistoryStore : IAsyncDisposable
{
    private const string MasterKeySecretName = "storage-mek-v1";
    private const string TableDictations = "dictation_records";
    private const string TableVocabulary = "vocabulary_entries";

    private readonly string _dbPath;
    private readonly ISecretStore _secretStore;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _indexLock = new();

    private AesGcmEnvelopeCipher? _cipher;
    private List<StoredDictationRecord> _memoryIndex = [];
    private bool _initialized;

    public string DatabasePath => _dbPath;

    public EncryptedHistoryStore(ISecretStore secretStore, string? dbPath = null)
    {
        _secretStore = secretStore;
        _dbPath = dbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EmberVox",
            "embervox.db");
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized) return;

            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var mek = await _secretStore.GetSecretAsync(MasterKeySecretName, ct).ConfigureAwait(false);
            if (mek is null || mek.Length != AesGcmEnvelopeCipher.KeySizeBytes)
            {
                mek = AesGcmEnvelopeCipher.GenerateMasterKey();
                await _secretStore.SetSecretAsync(MasterKeySecretName, mek, ct).ConfigureAwait(false);
            }

            _cipher = new AesGcmEnvelopeCipher(mek);
            CryptographicOperations.ZeroMemory(mek);

            await using var conn = OpenConnection();
            await conn.OpenAsync(ct).ConfigureAwait(false);

            await ExecNonQueryAsync(conn, """
                PRAGMA journal_mode = WAL;
                PRAGMA foreign_keys = ON;
                PRAGMA synchronous = NORMAL;
                PRAGMA busy_timeout = 3000;

                CREATE TABLE IF NOT EXISTS dictation_records (
                    id                  TEXT PRIMARY KEY,
                    created_utc_ms      INTEGER NOT NULL,
                    duration_ms         INTEGER NOT NULL,
                    word_count          INTEGER NOT NULL,
                    fillers_cleaned     INTEGER NOT NULL DEFAULT 0,
                    write_mode          TEXT NOT NULL,
                    detected_language   TEXT NULL,
                    provider_id         TEXT NOT NULL,
                    target_app_name     TEXT NOT NULL,
                    transcript_enc      BLOB NOT NULL,
                    raw_transcript_enc  BLOB NULL,
                    recording_enc       BLOB NULL,
                    recording_size      INTEGER NOT NULL DEFAULT 0,
                    is_reported         INTEGER NOT NULL DEFAULT 0,
                    used_fallback       INTEGER NOT NULL DEFAULT 0,
                    is_deleted          INTEGER NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS idx_dictation_created
                    ON dictation_records(created_utc_ms DESC) WHERE is_deleted = 0;

                CREATE TABLE IF NOT EXISTS vocabulary_entries (
                    id                  TEXT PRIMARY KEY,
                    updated_utc_ms      INTEGER NOT NULL,
                    scope_app           TEXT NULL,
                    is_enabled          INTEGER NOT NULL DEFAULT 1,
                    payload_enc         BLOB NOT NULL
                );

                CREATE TABLE IF NOT EXISTS app_settings (
                    key                 TEXT PRIMARY KEY,
                    value_json          TEXT NOT NULL,
                    updated_utc_ms      INTEGER NOT NULL
                );
                """, ct).ConfigureAwait(false);

            _initialized = true;
            await ReloadMemoryIndexAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<StoredDictationRecord> AddDictationAsync(
        string transcript,
        string? rawTranscript,
        int durationMs,
        int fillersCleaned,
        WriteLanguageMode writeMode,
        string? detectedLanguage,
        string providerId,
        string targetAppName,
        byte[]? wavRecordingBytes,
        bool usedOfflineFallback,
        int recordingsKeptDays = 30,
        DateTimeOffset? createdUtc = null,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        var id = Guid.CreateVersion7().ToString("N");
        var now = createdUtc ?? DateTimeOffset.UtcNow;
        var wordCount = CountWords(transcript);
        var txEnc = _cipher!.EncryptString(transcript, TableDictations, id);
        var rawEnc = rawTranscript is null ? null : _cipher.EncryptString(rawTranscript, TableDictations, id);
        var keepRecording = wavRecordingBytes is { Length: > 0 } && recordingsKeptDays > 0;
        var recEnc = keepRecording ? _cipher.Encrypt(wavRecordingBytes!, TableDictations, id) : null;
        var recSize = recEnc?.LongLength ?? 0L;

        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO dictation_records
            (id, created_utc_ms, duration_ms, word_count, fillers_cleaned, write_mode, detected_language,
             provider_id, target_app_name, transcript_enc, raw_transcript_enc, recording_enc, recording_size,
             is_reported, used_fallback, is_deleted)
            VALUES
            ($id, $ts, $dur, $wc, $fc, $wm, $lang, $pid, $app, $tx, $raw, $rec, $rsize, 0, $fb, 0);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$ts", now.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$dur", durationMs);
        cmd.Parameters.AddWithValue("$wc", wordCount);
        cmd.Parameters.AddWithValue("$fc", fillersCleaned);
        cmd.Parameters.AddWithValue("$wm", writeMode == WriteLanguageMode.English ? "english" : "as_spoken");
        cmd.Parameters.AddWithValue("$lang", (object?)detectedLanguage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pid", providerId);
        cmd.Parameters.AddWithValue("$app", string.IsNullOrWhiteSpace(targetAppName) ? "Unknown" : targetAppName);
        cmd.Parameters.AddWithValue("$tx", txEnc);
        cmd.Parameters.AddWithValue("$raw", (object?)rawEnc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rec", (object?)recEnc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rsize", recSize);
        cmd.Parameters.AddWithValue("$fb", usedOfflineFallback ? 1 : 0);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        var record = new StoredDictationRecord(
            Id: id,
            CreatedUtc: now,
            DurationMs: durationMs,
            WordCount: wordCount,
            FillersCleaned: fillersCleaned,
            WriteMode: writeMode,
            DetectedLanguage: detectedLanguage,
            ProviderId: providerId,
            TargetAppName: string.IsNullOrWhiteSpace(targetAppName) ? "Unknown" : targetAppName,
            Transcript: transcript,
            RawTranscript: rawTranscript,
            HasRecording: keepRecording,
            RecordingSizeBytes: recSize,
            IsReported: false,
            UsedOfflineFallback: usedOfflineFallback);

        lock (_indexLock)
        {
            _memoryIndex.Insert(0, record);
        }

        return record;
    }

    public IReadOnlyList<StoredDictationRecord> SearchMemoryIndex(string? query = null, bool onlyReported = false)
    {
        lock (_indexLock)
        {
            IEnumerable<StoredDictationRecord> q = _memoryIndex;
            if (onlyReported)
                q = q.Where(r => r.IsReported);

            if (!string.IsNullOrWhiteSpace(query))
            {
                var term = query.Trim();
                q = q.Where(r =>
                    r.Transcript.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    r.TargetAppName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            return q.ToList();
        }
    }

    public async Task<byte[]?> GetDecryptedRecordingAsync(string recordId, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT recording_enc FROM dictation_records WHERE id = $id AND is_deleted = 0;";
        cmd.Parameters.AddWithValue("$id", recordId);

        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (result is byte[] blob && blob.Length > 0)
            return _cipher!.Decrypt(blob, TableDictations, recordId);

        return null;
    }

    public async Task SetDeletedAsync(string recordId, bool isDeleted, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE dictation_records SET is_deleted = $del WHERE id = $id;";
        cmd.Parameters.AddWithValue("$del", isDeleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", recordId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await ReloadMemoryIndexAsync(ct).ConfigureAwait(false);
    }

    public async Task SetReportedAsync(string recordId, bool isReported, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE dictation_records SET is_reported = $rep WHERE id = $id;";
        cmd.Parameters.AddWithValue("$rep", isReported ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", recordId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        lock (_indexLock)
        {
            var idx = _memoryIndex.FindIndex(r => r.Id == recordId);
            if (idx >= 0)
                _memoryIndex[idx] = _memoryIndex[idx] with { IsReported = isReported };
        }
    }

    public async Task ClearAllReportsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await ExecNonQueryAsync(conn, "UPDATE dictation_records SET is_reported = 0 WHERE is_reported = 1;", ct).ConfigureAwait(false);

        lock (_indexLock)
        {
            for (int i = 0; i < _memoryIndex.Count; i++)
            {
                if (_memoryIndex[i].IsReported)
                    _memoryIndex[i] = _memoryIndex[i] with { IsReported = false };
            }
        }
    }

    public async Task DeleteAllHistoryAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await ExecNonQueryAsync(conn, "DELETE FROM dictation_records;", ct).ConfigureAwait(false);
        lock (_indexLock) { _memoryIndex.Clear(); }
    }

    public async Task<int> SweepExpiredRecordingsAsync(int keptDays, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        if (keptDays <= 0)
        {
            cmd.CommandText = "UPDATE dictation_records SET recording_enc = NULL, recording_size = 0 WHERE recording_enc IS NOT NULL;";
        }
        else
        {
            var cutoffMs = DateTimeOffset.UtcNow.AddDays(-keptDays).ToUnixTimeMilliseconds();
            cmd.CommandText = "UPDATE dictation_records SET recording_enc = NULL, recording_size = 0 WHERE recording_enc IS NOT NULL AND created_utc_ms < $cutoff;";
            cmd.Parameters.AddWithValue("$cutoff", cutoffMs);
        }

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected > 0)
            await ReloadMemoryIndexAsync(ct).ConfigureAwait(false);
        return affected;
    }

    public async Task<StorageStats> GetStatsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COUNT(*),
                COALESCE(SUM(CASE WHEN recording_enc IS NOT NULL THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(LENGTH(transcript_enc) + COALESCE(LENGTH(raw_transcript_enc), 0) + COALESCE(recording_size, 0)), 0),
                COALESCE(SUM(CASE WHEN is_reported = 1 THEN 1 ELSE 0 END), 0)
            FROM dictation_records
            WHERE is_deleted = 0;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return new StorageStats(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt64(2),
                reader.GetInt32(3));
        }

        return new StorageStats(0, 0, 0, 0);
    }

    public async Task<List<VocabEntry>> GetVocabularyAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var entries = new List<VocabEntry>();

        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, payload_enc FROM vocabulary_entries ORDER BY updated_utc_ms DESC;";

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.GetString(0);
            var enc = (byte[])reader[1];
            try
            {
                var json = _cipher!.DecryptString(enc, TableVocabulary, id);
                var entry = JsonSerializer.Deserialize<VocabEntry>(json);
                if (entry is not null)
                    entries.Add(entry);
            }
            catch
            {
                // Skip corrupted row rather than crashing startup
            }
        }

        return entries;
    }

    public async Task UpsertVocabularyAsync(VocabEntry entry, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.CreateVersion7().ToString("N") : entry.Id;
        var normalized = entry with { Id = id };
        var json = JsonSerializer.Serialize(normalized);
        var enc = _cipher!.EncryptString(json, TableVocabulary, id);

        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO vocabulary_entries (id, updated_utc_ms, scope_app, is_enabled, payload_enc)
            VALUES ($id, $ts, $scope, $en, $payload)
            ON CONFLICT(id) DO UPDATE SET
                updated_utc_ms = excluded.updated_utc_ms,
                scope_app = excluded.scope_app,
                is_enabled = excluded.is_enabled,
                payload_enc = excluded.payload_enc;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$scope", (object?)normalized.ScopeApp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$en", normalized.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$payload", enc);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteVocabularyAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM vocabulary_entries WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SaveSettingAsync<T>(string key, T value, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var json = JsonSerializer.Serialize(value);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_settings (key, value_json, updated_utc_ms)
            VALUES ($key, $val, $ts)
            ON CONFLICT(key) DO UPDATE SET value_json = excluded.value_json, updated_utc_ms = excluded.updated_utc_ms;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$val", json);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<T?> LoadSettingAsync<T>(string key, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value_json FROM app_settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (result is string json && !string.IsNullOrWhiteSpace(json))
        {
            try { return JsonSerializer.Deserialize<T>(json); } catch { return default; }
        }
        return default;
    }

    public async Task ReloadMemoryIndexAsync(CancellationToken ct = default)
    {
        var items = new List<StoredDictationRecord>();
        await using var conn = OpenConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_utc_ms, duration_ms, word_count, fillers_cleaned, write_mode,
                   detected_language, provider_id, target_app_name, transcript_enc, raw_transcript_enc,
                   (recording_enc IS NOT NULL), recording_size, is_reported, used_fallback
            FROM dictation_records
            WHERE is_deleted = 0
            ORDER BY created_utc_ms DESC
            LIMIT 2000;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.GetString(0);
            try
            {
                var txEnc = (byte[])reader[9];
                var tx = _cipher!.DecryptString(txEnc, TableDictations, id);
                string? raw = null;
                if (!reader.IsDBNull(10))
                    raw = _cipher.DecryptString((byte[])reader[10], TableDictations, id);

                items.Add(new StoredDictationRecord(
                    Id: id,
                    CreatedUtc: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                    DurationMs: reader.GetInt32(2),
                    WordCount: reader.GetInt32(3),
                    FillersCleaned: reader.GetInt32(4),
                    WriteMode: reader.GetString(5) == "as_spoken" ? WriteLanguageMode.AsSpoken : WriteLanguageMode.English,
                    DetectedLanguage: reader.IsDBNull(6) ? null : reader.GetString(6),
                    ProviderId: reader.GetString(7),
                    TargetAppName: reader.GetString(8),
                    Transcript: tx,
                    RawTranscript: raw,
                    HasRecording: reader.GetInt32(11) != 0,
                    RecordingSizeBytes: reader.GetInt64(12),
                    IsReported: reader.GetInt32(13) != 0,
                    UsedOfflineFallback: reader.GetInt32(14) != 0));
            }
            catch
            {
                // Skip undecryptable row gracefully
            }
        }

        lock (_indexLock)
        {
            _memoryIndex = items;
        }
    }

    private SqliteConnection OpenConnection() => new($"Data Source={_dbPath};Mode=ReadWriteCreate;Cache=Shared");

    private static async Task ExecNonQueryAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public ValueTask DisposeAsync()
    {
        _cipher?.Dispose();
        _cipher = null;
        lock (_indexLock) { _memoryIndex.Clear(); }
        _initLock.Dispose();
        return ValueTask.CompletedTask;
    }
}

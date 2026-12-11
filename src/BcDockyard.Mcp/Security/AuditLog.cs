using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Security;

/// <summary>One audit record (docs/requirements.md section 5.4). Serialized as one JSON line.</summary>
public sealed record AuditEntry(
    string Tool,
    IReadOnlyList<string> Containers,
    string Outcome,
    string? JobId = null,
    string? PlanId = null,
    string? SelectionMethod = null,
    string? Detail = null,
    IReadOnlyList<string>? Plan = null);

/// <summary>Raised when an audit record cannot be written. State-changing work is refused then (fail closed).</summary>
public sealed class AuditException : Exception
{
    public AuditException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// JSON-lines audit trail of state-changing calls: <c>audit-YYYYMMDD.jsonl</c> in the audit folder, one file per UTC day,
/// kept 30 days, every field redacted. Thread-safe.
/// </summary>
public sealed class AuditLog
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly string _user;
    private readonly object _gate = new();
    private DateOnly _lastCleanup = DateOnly.MinValue;

    public AuditLog(string directory, TimeProvider? time = null, ILogger? logger = null, string? user = null)
    {
        _directory = directory;
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _user = user ?? $"{Environment.UserDomainName}\\{Environment.UserName}";
    }

    public string DirectoryPath => _directory;

    public static string FileNameFor(DateTimeOffset utc) => $"audit-{utc.UtcDateTime:yyyyMMdd}.jsonl";

    /// <summary>Appends the entry. Throws <see cref="AuditException"/> when the file cannot be written.</summary>
    public void Write(AuditEntry entry)
    {
        var now = _time.GetUtcNow();
        var record = new Dictionary<string, object?>
        {
            ["timestampUtc"] = now.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            ["user"] = Redactor.Redact(_user),
            ["tool"] = Redactor.Redact(entry.Tool),
            ["containers"] = entry.Containers.Select(c => Redactor.Redact(c)).ToList(),
            ["jobId"] = entry.JobId,
            ["planId"] = entry.PlanId,
            ["selectionMethod"] = entry.SelectionMethod,
            ["outcome"] = Redactor.Redact(entry.Outcome),
            ["detail"] = Redactor.Redact(entry.Detail),

            // What an apply job was about to change (the plan's summary lines): plans live only in memory, so without this a
            // planId in the audit file says nothing after a restart.
            ["plan"] = entry.Plan?.Select(line => Redactor.Redact(line)).ToList(),
        };

        var line = JsonSerializer.Serialize(record, JsonOptions) + "\n";
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                AppendWithRetry(Path.Combine(_directory, FileNameFor(now)), line);
                CleanupLocked(now);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogError("Audit log write failed: {Message}", Redactor.RedactText(ex.Message));
            throw new AuditException("The audit log cannot be written, so the operation was refused: " + Redactor.RedactText(ex.Message), ex);
        }
    }

    // Several server processes (VS Code windows, Copilot CLI) append to the same daily file. Writers exclude each other (FileShare.None, so
    // concurrent appends cannot overwrite one another); a sharing violation means another writer is mid-append: retry.
    private static void AppendWithRetry(string path, string line)
    {
        var bytes = new UTF8Encoding(false).GetBytes(line);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
                stream.Write(bytes);
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(10 + attempt);
            }
        }
    }

    /// <summary>Deletes audit files older than the retention period. Called at startup and once per day on write.</summary>
    public void Cleanup()
    {
        lock (_gate)
        {
            CleanupLocked(_time.GetUtcNow());
        }
    }

    private void CleanupLocked(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (_lastCleanup == today || !Directory.Exists(_directory))
        {
            return;
        }

        _lastCleanup = today;
        var cutoff = now.UtcDateTime - Retention;
        foreach (var file in Directory.EnumerateFiles(_directory, "audit-*.jsonl"))
        {
            try
            {
                var name = Path.GetFileNameWithoutExtension(file); // audit-YYYYMMDD
                if (name.Length == 14 &&
                    DateTime.TryParseExact(name[6..], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var day) &&
                    day < cutoff.Date)
                {
                    File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning("Could not delete old audit file {File}: {Message}", Path.GetFileName(file), Redactor.RedactText(ex.Message));
            }
        }
    }
}

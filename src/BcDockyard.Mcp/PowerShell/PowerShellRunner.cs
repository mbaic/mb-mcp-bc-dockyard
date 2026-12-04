using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.Security;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>Source of the resolved PowerShell hosts. Resolution can take a while, so callers await it.</summary>
public interface IPowerShellHostSource
{
    Task<HostResolution> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Runs one runner call on one host. Faked in fallback tests.</summary>
public interface IHostExecutor
{
    Task<PowerShellResult> ExecuteAsync(
        PowerShellHost host,
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

/// <summary>What the tools and the job manager call.</summary>
public interface IPowerShellRunner
{
    Task<PowerShellResult> RunAsync(
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        bool isReadOnly,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

/// <summary>Host source that resolves once, in the background, and logs the outcome to stderr.</summary>
public sealed class PowerShellHostSource : IPowerShellHostSource
{
    private readonly Lazy<Task<HostResolution>> _resolution;

    public PowerShellHostSource(ServerOptions options, PowerShellHostResolver resolver, ILogger<PowerShellHostSource> logger)
    {
        _resolution = new Lazy<Task<HostResolution>>(
            async () =>
            {
                try
                {
                    var candidates = PowerShellHostResolver.DiscoverPwshCandidates(
                        options.PwshPath,
                        Environment.GetEnvironmentVariable("PATH"),
                        Environment.GetEnvironmentVariable("ProgramFiles"));
                    var result = await resolver.ResolveAsync(options.Mode, candidates, PowerShellHostResolver.WindowsPowerShellPath(), CancellationToken.None).ConfigureAwait(false);
                    logger.LogInformation(
                        "PowerShell host: {Primary}; fallback: {Fallback}",
                        result.Primary?.Display,
                        result.Fallback?.Display ?? "none");
                    return result;
                }
                catch (PowerShellHostException ex)
                {
                    logger.LogError("{Message}", Redactor.RedactText(ex.Message));
                    throw;
                }
            },
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Starts the resolution without waiting for it (called when the server starts).</summary>
    public void Start() => _ = _resolution.Value.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public Task<HostResolution> GetAsync(CancellationToken cancellationToken) => _resolution.Value.WaitAsync(cancellationToken);
}

/// <summary>Policy layer: host selection, the single read-only retry on 5.1, hints for state changes (plan section 7.6).</summary>
public sealed class PowerShellRunner : IPowerShellRunner
{
    private readonly ServerOptions _options;
    private readonly IPowerShellHostSource _hosts;
    private readonly IHostExecutor _executor;
    private readonly ILogger<PowerShellRunner> _logger;
    private readonly SemaphoreSlim _policyGate = new(1, 1);
    private FallbackPolicy? _policy;

    public PowerShellRunner(ServerOptions options, IPowerShellHostSource hosts, IHostExecutor executor, ILogger<PowerShellRunner> logger)
    {
        _options = options;
        _hosts = hosts;
        _executor = executor;
        _logger = logger;
    }

    public async Task<PowerShellResult> RunAsync(
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        bool isReadOnly,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        FallbackPolicy policy;
        try
        {
            policy = await GetPolicyAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PowerShellHostException ex)
        {
            return PowerShellResult.Failure(Redactor.RedactText(ex.Message), "Fix the PowerShell setup and restart the MCP server.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new PowerShellResult { Ok = false, Cancelled = true, ErrorMessage = "cancelled" };
        }

        var first = policy.FirstHost(isReadOnly);
        var result = await _executor.ExecuteAsync(first, operation, parameters, timeout, cancellationToken).ConfigureAwait(false);
        result = result with { PsHost = first.Display };

        if (result.Ok)
        {
            policy.Record(operation, fellBack: false, succeededOnFirstHost: true);
            return result;
        }

        if (result.TimedOut || result.Cancelled)
        {
            return result;
        }

        var retry = policy.RetryHost(isReadOnly, first);
        if (retry is null)
        {
            policy.Record(operation, fellBack: false, succeededOnFirstHost: false);
            var hint = policy.HintForStateChange(isReadOnly, first);
            return hint is not null && result.Hint is null ? result with { Hint = hint } : result;
        }

        var firstError = FirstLine(result.ErrorMessage);
        _logger.LogWarning("{Operation} failed on {Host}; retrying once on {Fallback}: {Error}", operation, first.Display, retry.Display, firstError);
        var second = await _executor.ExecuteAsync(retry, operation, parameters, timeout, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>(second.Warnings) { $"fell back to Windows PowerShell 5.1: {firstError}" };
        second = second with { PsHost = retry.Display, FellBack = true, Warnings = warnings };

        if (policy.Record(operation, fellBack: true, succeededOnFirstHost: false))
        {
            _logger.LogWarning("{Operation} fell back {Count} times in a row: read-only calls now start on Windows PowerShell 5.1.", operation, FallbackPolicy.SwitchAfter);
        }

        return second;
    }

    private async Task<FallbackPolicy> GetPolicyAsync(CancellationToken ct)
    {
        if (_policy is { } ready)
        {
            return ready;
        }

        var resolution = await _hosts.GetAsync(ct).ConfigureAwait(false);
        await _policyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return _policy ??= new FallbackPolicy(_options.Mode, resolution.Primary!, resolution.Fallback);
        }
        finally
        {
            _policyGate.Release();
        }
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "unknown error";
        }

        var line = text.Split('\n', 2)[0].Trim();
        return line.Length > 200 ? line[..200] + "..." : line;
    }
}

/// <summary>
/// Starts the runner script as a child process (plan section 7.6, "Process execution"): ArgumentList, request on stdin, result in a
/// temp file, bounded log tail, global concurrency limit, process tree killed on timeout or cancellation.
/// </summary>
public sealed class PowerShellProcessExecutor : IHostExecutor, IDisposable
{
    public const int MaxLogLines = 200;
    public const int MaxLogLineLength = 500;
    public const int MaxResultFileBytes = 8 * 1024 * 1024;
    public const int TailLinesInResult = 20;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly ServerOptions _options;
    private readonly ILogger<PowerShellProcessExecutor> _logger;
    private readonly SemaphoreSlim _slots;
    private readonly string _tempDirectory;

    public PowerShellProcessExecutor(ServerOptions options, ILogger<PowerShellProcessExecutor> logger, string? tempDirectory = null)
    {
        _options = options;
        _logger = logger;
        _slots = new SemaphoreSlim(options.MaxParallel, options.MaxParallel);
        _tempDirectory = tempDirectory ?? TempFiles.EnsureDirectory();
        TempFiles.CleanStale(_tempDirectory, logger: logger);
    }

    public void Dispose() => _slots.Dispose();

    public async Task<PowerShellResult> ExecuteAsync(
        PowerShellHost host,
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // The timeout covers waiting for a free slot as well as the run itself.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await _slots.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Interrupted(host, timeout, cancellationToken, Array.Empty<string>());
        }

        try
        {
            return await RunProcessAsync(host, operation, parameters, timeout, deadline.Token, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<PowerShellResult> RunProcessAsync(
        PowerShellHost host,
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        TimeSpan timeout,
        CancellationToken deadlineToken,
        CancellationToken callerToken)
    {
        var resultPath = TempFiles.NewResultPath(_tempDirectory);
        var log = new LogRing(MaxLogLines, MaxLogLineLength);
        var info = new ProcessStartInfo(host.Path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in new[]
                 {
                     "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                     "-File", _options.RunnerScriptPath, "-ResultPath", resultPath,
                 })
        {
            info.ArgumentList.Add(argument);
        }

        var request = JsonSerializer.Serialize(new { operation, parameters });
        using var process = new Process { StartInfo = info };
        try
        {
            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return PowerShellResult.Failure(
                    $"Cannot start PowerShell ({host.Display}): {Redactor.RedactText(ex.Message)}",
                    "Check that PowerShell is installed and BCDOCKYARD_PWSH_PATH is correct.",
                    host.Display);
            }

            var pumps = Task.WhenAll(
                PumpAsync(process.StandardOutput, log, operation),
                PumpAsync(process.StandardError, log, operation));

            try
            {
                try
                {
                    await process.StandardInput.WriteAsync(request.AsMemory(), deadlineToken).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The child closed stdin early (crashed). The exit code and the log tell the story.
                }

                await process.WaitForExitAsync(deadlineToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                SystemProcessLauncher.KillTree(process);
                await WaitQuietlyAsync(process).ConfigureAwait(false);
                await DrainAsync(pumps).ConfigureAwait(false);
                return Interrupted(host, timeout, callerToken, log.Snapshot(TailLinesInResult));
            }

            await DrainAsync(pumps).ConfigureAwait(false);
            return ReadResult(host, process.ExitCode, resultPath, log);
        }
        finally
        {
            TryDelete(resultPath);
        }
    }

    private PowerShellResult Interrupted(PowerShellHost host, TimeSpan timeout, CancellationToken callerToken, IReadOnlyList<string> tail)
    {
        var cancelled = callerToken.IsCancellationRequested;
        return new PowerShellResult
        {
            Ok = false,
            Cancelled = cancelled,
            TimedOut = !cancelled,
            ErrorMessage = cancelled ? "cancelled" : $"timed out after {timeout.TotalSeconds:0} s",
            Hint = cancelled ? null : "The operation was stopped. For long operations use the job tools, or raise BCDOCKYARD_TIMEOUT_SECONDS.",
            LogTail = Redacted(tail),
            PsHost = host.Display,
        };
    }

    private PowerShellResult ReadResult(PowerShellHost host, int exitCode, string resultPath, LogRing log)
    {
        var tail = Redacted(log.Snapshot(TailLinesInResult));
        string text;
        try
        {
            var file = new FileInfo(resultPath);
            if (!file.Exists)
            {
                return RunnerFailed(host, exitCode, tail, "no result file was written");
            }

            if (file.Length > MaxResultFileBytes)
            {
                return RunnerFailed(host, exitCode, tail, $"the result file is larger than {MaxResultFileBytes / (1024 * 1024)} MB");
            }

            text = File.ReadAllText(resultPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RunnerFailed(host, exitCode, tail, "the result file could not be read: " + ex.Message);
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okElement) ||
                okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return RunnerFailed(host, exitCode, tail, "the result file has no 'ok' flag");
            }

            if (okElement.GetBoolean())
            {
                JsonElement? data = null;
                if (root.TryGetProperty("data", out var dataElement))
                {
                    data = Redactor.RedactElement(dataElement);
                }

                var warnings = new List<string>();
                if (root.TryGetProperty("warnings", out var warningsElement) && warningsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in warningsElement.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            warnings.Add(Redactor.RedactText(item.GetString() ?? string.Empty));
                        }
                    }
                }

                return new PowerShellResult { Ok = true, Data = data, Warnings = warnings, LogTail = tail, PsHost = host.Display, ExitCode = exitCode };
            }

            string message = "PowerShell operation failed";
            string? type = null;
            string? hint = null;
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                message = ReadString(error, "message") ?? message;
                type = ReadString(error, "type");
                hint = ReadString(error, "hint");
            }

            return new PowerShellResult
            {
                Ok = false,
                ErrorMessage = Redactor.RedactText(message),
                ErrorType = type,
                Hint = Redactor.Redact(hint),
                LogTail = tail,
                PsHost = host.Display,
                ExitCode = exitCode,
            };
        }
        catch (JsonException)
        {
            return RunnerFailed(host, exitCode, tail, "the result file is not valid JSON");
        }
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PowerShellResult RunnerFailed(PowerShellHost host, int exitCode, IReadOnlyList<string> tail, string why) =>
        new()
        {
            Ok = false,
            ErrorMessage = $"PowerShell runner failed (exit code {exitCode}): {why}.",
            Hint = "See logTail. If this is a PowerShell compatibility issue, try BCDOCKYARD_POWERSHELL=powershell.",
            LogTail = tail,
            PsHost = host.Display,
            ExitCode = exitCode,
        };

    private static IReadOnlyList<string> Redacted(IReadOnlyList<string> lines) =>
        lines.Select(l => Redactor.RedactText(l)).ToList();

    private async Task PumpAsync(StreamReader reader, LogRing log, string operation)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                log.Add(line);
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("[{Operation}] {Line}", operation, Redactor.RedactText(line.Length > MaxLogLineLength ? line[..MaxLogLineLength] : line));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The pipe closed with the process.
        }
    }

    private static async Task DrainAsync(Task pumps)
    {
        // A grandchild that inherited the pipes could keep them open: do not wait for it forever.
        try
        {
            await pumps.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    private static async Task WaitQuietlyAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("Could not delete temp file {File}: {Message}", Path.GetFileName(path), ex.Message);
        }
    }
}

/// <summary>Bounded ring buffer of output lines (last N lines, each cut to a maximum length).</summary>
public sealed class LogRing
{
    private readonly int _capacity;
    private readonly int _maxLength;
    private readonly Queue<string> _lines = new();
    private readonly object _gate = new();

    public LogRing(int capacity, int maxLength)
    {
        _capacity = capacity;
        _maxLength = maxLength;
    }

    public void Add(string line)
    {
        var cut = line.Length > _maxLength ? line[.._maxLength] : line;
        lock (_gate)
        {
            if (_lines.Count >= _capacity)
            {
                _lines.Dequeue();
            }

            _lines.Enqueue(cut);
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _lines.Count;
            }
        }
    }

    /// <summary>The last <paramref name="count"/> lines, oldest first.</summary>
    public IReadOnlyList<string> Snapshot(int count)
    {
        lock (_gate)
        {
            return _lines.Skip(Math.Max(0, _lines.Count - count)).ToList();
        }
    }
}

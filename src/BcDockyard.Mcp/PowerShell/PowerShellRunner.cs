using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BcDockyard.Mcp.Hosting;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.Security;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>Source of the checked PowerShell host. The check can take a while, so callers await it.</summary>
public interface IPowerShellHostSource
{
    Task<HostResolution> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Runs one runner call. Faked in tests.</summary>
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
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

/// <summary>Host source that checks once, in the background, and logs the outcome to stderr.</summary>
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
                    var result = await resolver.ResolveAsync(
                        options.PowerShellPath ?? PowerShellHostResolver.WindowsPowerShellPath(), CancellationToken.None).ConfigureAwait(false);
                    logger.LogInformation("PowerShell host: {Path}; BcContainerHelper {Version}", result.Host.Path, result.BcContainerHelperVersion);
                    if (result.BcContainerHelperVersion != ServerInfo.TestedBcContainerHelper)
                    {
                        // The server is tested against exactly one version (.github/pins.psd1): say so when the machine differs.
                        logger.LogWarning(
                            "BcContainerHelper {Version} is loaded; bc-dockyard was tested with {Tested}. If calls fail, go back to the tested version.",
                            result.BcContainerHelperVersion,
                            ServerInfo.TestedBcContainerHelper);
                    }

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

    /// <summary>Starts the check without waiting for it (called when the server starts).</summary>
    public void Start() => _ = _resolution.Value.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public Task<HostResolution> GetAsync(CancellationToken cancellationToken) => _resolution.Value.WaitAsync(cancellationToken);
}

/// <summary>
/// Runs one operation on the checked host. A failed call is never retried: a retry could repeat a stop or restart, and
/// a domain error such as "container not running" would only fail again.
/// </summary>
public sealed class PowerShellRunner : IPowerShellRunner
{
    private readonly IPowerShellHostSource _hosts;
    private readonly IHostExecutor _executor;

    public PowerShellRunner(IPowerShellHostSource hosts, IHostExecutor executor)
    {
        _hosts = hosts;
        _executor = executor;
    }

    public async Task<PowerShellResult> RunAsync(
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        HostResolution resolution;
        try
        {
            resolution = await _hosts.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PowerShellHostException ex)
        {
            return PowerShellResult.Failure(Redactor.RedactText(ex.Message), "Fix the PowerShell setup and restart the MCP server.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new PowerShellResult { Ok = false, Cancelled = true, ErrorMessage = "cancelled" };
        }

        return await _executor.ExecuteAsync(resolution.Host, operation, parameters, timeout, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Starts the runner script as a child process: ArgumentList, request on stdin, result in a
/// temp file, bounded log tail, global concurrency limit, process tree killed on timeout or cancellation.
/// </summary>
public sealed class PowerShellProcessExecutor : IHostExecutor, IDisposable
{
    public const int MaxLogLines = 200;
    public const int MaxLogLineLength = 500;
    public const int MaxResultFileBytes = 8 * 1024 * 1024;
    public const int TailLinesInResult = 20;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    // Two pools (review 2026-12-08 #3): state-changing operations are the long ones (jobs). If they shared the pool of
    // interactive calls, two running jobs would block list_containers and every other read for up to the job timeout.
    private static readonly HashSet<string> StateChangingOperations =
        new(StringComparer.Ordinal) { "restart_container", "stop_container", "install_apps", "uninstall_apps" };

    private readonly ServerOptions _options;
    private readonly ILogger<PowerShellProcessExecutor> _logger;
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _jobSlots;
    private readonly string _tempDirectory;

    public PowerShellProcessExecutor(ServerOptions options, ILogger<PowerShellProcessExecutor> logger, string? tempDirectory = null)
    {
        _options = options;
        _logger = logger;
        _slots = new SemaphoreSlim(options.MaxParallel, options.MaxParallel);
        _jobSlots = new SemaphoreSlim(options.MaxParallel, options.MaxParallel);
        _tempDirectory = tempDirectory ?? TempFiles.EnsureDirectory();
        TempFiles.CleanStale(_tempDirectory, logger: logger);
    }

    public void Dispose()
    {
        _slots.Dispose();
        _jobSlots.Dispose();
    }

    public async Task<PowerShellResult> ExecuteAsync(
        PowerShellHost host,
        string operation,
        IReadOnlyDictionary<string, object?> parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // Waiting for a free slot is not part of the timeout: with many containers the later calls would otherwise
        // time out without ever having run. Only the caller can cancel the wait.
        var slots = StateChangingOperations.Contains(operation) ? _jobSlots : _slots;
        try
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Never started: nothing can have changed.
            return Interrupted(operation, timeout, Array.Empty<string>(), started: false, cancellationToken);
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            return await RunProcessAsync(host, operation, parameters, timeout, deadline.Token, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            slots.Release();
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
            // Never the inherited working directory: MCP clients often start the server in the open (untrusted) workspace.
            WorkingDirectory = AppContext.BaseDirectory,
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

        ChildEnvironment.RemovePowerShell7Modules(info);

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
                    $"Cannot start PowerShell ({host.Path}): {Redactor.RedactText(ex.Message)}",
                    "Check that Windows PowerShell 5.1 is installed.");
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
                return Interrupted(operation, timeout, log.Snapshot(TailLinesInResult), started: true, callerToken);
            }

            await DrainAsync(pumps).ConfigureAwait(false);
            return ReadResult(process.ExitCode, resultPath, log);
        }
        finally
        {
            TryDelete(resultPath);
        }
    }

    private PowerShellResult Interrupted(string operation, TimeSpan timeout, IReadOnlyList<string> tail, bool started, CancellationToken callerToken)
    {
        var cancelled = callerToken.IsCancellationRequested;
        if (started && StateChangingOperations.Contains(operation))
        {
            // Killing the host side does not stop what BcContainerHelper already started inside the container (review
            // 2026-12-08 #1). Say so instead of "cancelled"/"try again": a retry or restart could collide with it.
            return new PowerShellResult
            {
                Ok = false,
                Cancelled = cancelled,
                TimedOut = !cancelled,
                OutcomeUnknown = true,
                ErrorMessage = (cancelled ? "interrupted" : $"interrupted after the {timeout.TotalSeconds:0} s time limit")
                    + ": the operation may still be running inside the container; outcome unknown.",
                Hint = "Do not retry, restart or stop yet. Check get_container_status and list_apps until the container is idle, then run a new preview.",
                LogTail = Redacted(tail),
            };
        }

        return new PowerShellResult
        {
            Ok = false,
            Cancelled = cancelled,
            TimedOut = !cancelled,
            ErrorMessage = cancelled ? "cancelled" : $"timed out after {timeout.TotalSeconds:0} s",
            Hint = cancelled ? null : "The operation was stopped at its time limit. A first call after the container started is slower; try once more when the container is idle, and tell the user if it times out again.",
            LogTail = Redacted(tail),
        };
    }

    private PowerShellResult ReadResult(int exitCode, string resultPath, LogRing log)
    {
        var tail = Redacted(log.Snapshot(TailLinesInResult));
        string text;
        try
        {
            var file = new FileInfo(resultPath);
            if (!file.Exists)
            {
                return RunnerFailed(exitCode, tail, "no result file was written");
            }

            if (file.Length > MaxResultFileBytes)
            {
                return RunnerFailed(exitCode, tail, $"the result file is larger than {MaxResultFileBytes / (1024 * 1024)} MB");
            }

            text = File.ReadAllText(resultPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RunnerFailed(exitCode, tail, "the result file could not be read: " + ex.Message);
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okElement) ||
                okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return RunnerFailed(exitCode, tail, "the result file has no 'ok' flag");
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

                return new PowerShellResult { Ok = true, Data = data, Warnings = warnings, LogTail = tail, ExitCode = exitCode };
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
                    ExitCode = exitCode,
            };
        }
        catch (JsonException)
        {
            return RunnerFailed(exitCode, tail, "the result file is not valid JSON");
        }
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PowerShellResult RunnerFailed(int exitCode, IReadOnlyList<string> tail, string why) =>
        new()
        {
            Ok = false,
            ErrorMessage = $"PowerShell runner failed (exit code {exitCode}): {why}.",
            Hint = "See logTail.",
            LogTail = tail,
            ExitCode = exitCode,
        };

    private static IReadOnlyList<string> Redacted(IReadOnlyList<string> lines) =>
        lines.Select(l => Redactor.RedactText(l)).ToList();

    private async Task PumpAsync(StreamReader reader, LogRing log, string operation)
    {
        try
        {
            // Not ReadLineAsync: a child that writes a huge line without a newline would be held in memory in full.
            // Each line is cut at MaxLogLineLength while it is read; the rest of the line is dropped.
            var buffer = new char[4096];
            var line = new StringBuilder();
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] == '\n')
                    {
                        Flush(line, log, operation);
                    }
                    else if (buffer[i] != '\r' && line.Length < MaxLogLineLength)
                    {
                        line.Append(buffer[i]);
                    }
                }
            }

            if (line.Length > 0)
            {
                Flush(line, log, operation);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The pipe closed with the process.
        }
    }

    private void Flush(StringBuilder line, LogRing log, string operation)
    {
        var text = line.ToString();
        line.Clear();
        log.Add(text);
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("[{Operation}] {Line}", operation, Redactor.RedactText(text));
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

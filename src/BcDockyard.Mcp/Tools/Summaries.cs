using System.Globalization;
using System.Text.Json;
using BcDockyard.Mcp.Jobs;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// The short readable summary that starts every result (like the output of the reference menu). The JSON details follow
/// in a second text block. Everything here works on already validated tool output and never throws.
/// </summary>
public static class Summaries
{
    /// <summary>One line about one container's data, per operation.</summary>
    public static string Describe(string operation, JsonElement? data)
    {
        if (data is not { } d)
        {
            return "ok";
        }

        switch (operation)
        {
            case "get_container_status":
            {
                var parts = new List<string> { Str(d, "state") ?? "unknown" };
                var version = Str(d, "bcVersion");
                if (!string.IsNullOrEmpty(version))
                {
                    var country = Str(d, "country");
                    parts.Add($"BC {version}" + (string.IsNullOrEmpty(country) ? string.Empty : $" ({country})"));
                }

                if (d.TryGetProperty("cpuPercent", out var cpu) && cpu.ValueKind == JsonValueKind.Number)
                {
                    parts.Add($"CPU {cpu.GetDouble().ToString("0.#", CultureInfo.InvariantCulture)}%");
                }

                var memory = Str(d, "memoryUsage");
                if (!string.IsNullOrEmpty(memory))
                {
                    parts.Add("memory " + memory);
                }

                return string.Join(", ", parts);
            }

            case "get_container_logs":
            {
                var lines = d.TryGetProperty("lines", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) ? count : 0;
                var truncated = d.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True;
                return $"{lines} log line(s)" + (truncated ? " (shortened to 64 KB)" : string.Empty);
            }

            case "get_event_log_errors":
            {
                var count = d.ValueKind == JsonValueKind.Array ? d.GetArrayLength() : 0;
                return count == 0 ? "no error events" : $"{count} error event(s), newest first";
            }

            case "list_apps":
            {
                if (d.ValueKind != JsonValueKind.Array)
                {
                    return "ok";
                }

                var total = d.GetArrayLength();
                var installed = d.EnumerateArray().Count(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("isInstalled", out var i) && i.ValueKind == JsonValueKind.True);
                return $"{total} app(s), {installed} installed";
            }

            case "get_api_access_info":
            {
                var protocol = Str(d, "protocol");
                var host = Str(d, "hostName");
                var port = d.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var portNumber) ? portNumber.ToString(CultureInfo.InvariantCulture) : null;
                var api = d.TryGetProperty("apiServicesEnabled", out var a) && a.ValueKind == JsonValueKind.True ? "API services on" : "API services off";
                return $"{protocol}://{host}:{port}, {api}";
            }

            default:
                return "ok";
        }
    }

    /// <summary>"1 of 2 containers succeeded; failed: bc-b", or "All 2 containers succeeded." (empty for a single container).</summary>
    public static string CountLine(int total, IReadOnlyList<string> failed)
    {
        if (total <= 1)
        {
            return string.Empty;
        }

        return failed.Count == 0
            ? $"All {total} containers succeeded."
            : $"{total - failed.Count} of {total} containers succeeded; failed: {string.Join(", ", failed)}";
    }

    /// <summary>Header plus one line per container for a job (running or finished).</summary>
    public static string ForJob(JobInfo job)
    {
        var title = Title(job.Operation);
        var lines = new List<string>();
        if (job.Status == JobStatus.Running)
        {
            lines.Add($"{title} is still running (job {job.JobId}). Check again with get_job_status.");
        }
        else
        {
            var partly = job.PartiallySucceeded ? " (partly done)" : string.Empty;
            lines.Add($"{title}: {job.Status}{partly} after {job.ElapsedSeconds.ToString("0", CultureInfo.InvariantCulture)} s." + (job.Error is null ? string.Empty : " " + job.Error));
        }

        foreach (var step in job.Steps)
        {
            lines.Add($"{step.Container}: {StepLine(job.Operation, step)}");
        }

        return string.Join('\n', lines);
    }

    private static string StepLine(string operation, JobStepInfo step)
    {
        switch (step.Status)
        {
            case StepStatus.Failed:
                return "FAILED - " + (step.Error ?? "see details");
            case StepStatus.Interrupted:
                return "INTERRUPTED - outcome unknown, the operation may still be running in the container";
            case StepStatus.NotRun:
                return "not run";
            case StepStatus.Pending:
                return "waiting";
            case StepStatus.Running:
                return "running";
        }

        if (step.Result is not { ValueKind: JsonValueKind.Object } r)
        {
            return "done";
        }

        if (operation is "restart_container" or "stop_container")
        {
            var action = Str(r, "action");
            var before = Str(r, "previousState");
            return action switch
            {
                "none" => "already stopped, nothing to do",
                "started" => "started (was " + (before ?? "stopped") + ")",
                "restarted" => "restarted",
                "stopped" => "stopped",
                _ => "done",
            };
        }

        if (r.TryGetProperty("perApp", out var perApp) && perApp.ValueKind == JsonValueKind.Array)
        {
            var outcomes = perApp.EnumerateArray().Select(a => Str(a, "outcome")).ToList();
            var verb = operation == "uninstall_apps" ? "uninstall/unpublish steps" : "install/upgrade steps";
            var text = $"{outcomes.Count(o => o == "done")} of {outcomes.Count} {verb} done";
            var skipped = outcomes.Count(o => o == "skipped");
            return skipped > 0 ? text + $", {skipped} skipped" : text;
        }

        return "done";
    }

    public static string Title(string operation) => operation switch
    {
        "restart_container" => "Restart",
        "stop_container" => "Stop",
        "uninstall_apps" => "App uninstall",
        "install_apps" => "App install",
        _ => operation,
    };

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

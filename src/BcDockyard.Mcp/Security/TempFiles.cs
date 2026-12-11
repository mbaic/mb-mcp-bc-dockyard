using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Security;

/// <summary>
/// Per-user temp folder for runner result files (docs/requirements.md section 5.4): restricted to the current user (ACL on Windows,
/// mode 700 elsewhere), unique file names, stale files and stage folders (older than 1 hour) removed at startup.
/// </summary>
public static class TempFiles
{
    public const string FilePrefix = "bcdockyard-";

    /// <summary>Prefix of the install stage folders (copies of .app files) that the module creates here.</summary>
    public const string StagePrefix = "stage-";
    /// <summary>Name of the lock file an install holds open inside its stage folder.</summary>
    public const string StageLockName = ".lock";
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);

    /// <summary>Creates the folder (if needed) with a user-only ACL and returns its path.</summary>
    public static string EnsureDirectory(string? root = null)
    {
        var path = Path.Combine(root ?? Path.GetTempPath(), "bc-dockyard");

        // Setting an ACL on a link would change its target, so a link in this place is refused, not followed.
        if (Directory.Exists(path) && new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException($"'{path}' is a link (reparse point); bc-dockyard does not use it. Remove it and restart.");
        }

        if (OperatingSystem.IsWindows())
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The current Windows user has no SID.");
            security.AddAccessRule(new FileSystemAccessRule(
                user,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            if (Directory.Exists(path))
            {
                new DirectoryInfo(path).SetAccessControl(security);
            }
            else
            {
                new DirectoryInfo(path).Create(security);
            }
        }
        else if (Directory.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    public static string NewResultPath(string directory) => Path.Combine(directory, $"{FilePrefix}{Guid.NewGuid():N}.json");

    /// <summary>Deletes result files and stage folders older than <see cref="StaleAfter"/>. Never throws.</summary>
    public static int CleanStale(string directory, TimeProvider? time = null, ILogger? logger = null)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var deleted = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, FilePrefix + "*.json"))
            {
                try
                {
                    if (now - File.GetLastWriteTimeUtc(file) > StaleAfter)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger?.LogDebug("Could not delete stale temp file {File}: {Message}", Path.GetFileName(file), ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            logger?.LogDebug("Temp folder cleanup skipped: {Message}", ex.Message);
        }

        return deleted + CleanStaleStageFolders(directory, now, logger);
    }

    // A killed PowerShell child never runs its finally block, so its stage folder (up to 2 GB of .app copies) would stay.
    // A running install holds an exclusive handle on stage-*\.lock (Invoke-BcDockyardInstall.ps1), so a folder is removed only when
    // it is older than 1 hour AND that lock can be taken: another server instance (any job timeout) never deletes a live stage (N6).
    // Links are never followed or deleted here.
    private static int CleanStaleStageFolders(string directory, DateTime now, ILogger? logger)
    {
        var deleted = 0;
        try
        {
            foreach (var path in Directory.EnumerateDirectories(directory, StagePrefix + "*"))
            {
                try
                {
                    var info = new DirectoryInfo(path);
                    if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && now - info.LastWriteTimeUtc > StaleAfter)
                    {
                        if (StageIsLocked(path))
                        {
                            continue; // an install is still running in this stage
                        }

                        info.Delete(recursive: true);
                        deleted++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger?.LogDebug("Could not delete stale stage folder {Folder}: {Message}", Path.GetFileName(path), ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            logger?.LogDebug("Stage folder cleanup skipped: {Message}", ex.Message);
        }

        return deleted;
    }

    /// <summary>True while an install holds the stage's lock file. A stage without a lock file is just stale; an unreadable one counts as in use.</summary>
    private static bool StageIsLocked(string stagePath)
    {
        try
        {
            // Taken and released at once: the folder cannot be deleted while this handle is open.
            using var probe = new FileStream(Path.Combine(stagePath, StageLockName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}

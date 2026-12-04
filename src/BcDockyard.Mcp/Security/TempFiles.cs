using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Security;

/// <summary>
/// Per-user temp folder for runner result files (plan section 13.4): restricted to the current user (ACL on Windows,
/// mode 700 elsewhere), unique file names, stale files (older than 1 hour) removed at startup.
/// </summary>
public static class TempFiles
{
    public const string FilePrefix = "bcdockyard-";
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);

    /// <summary>Creates the folder (if needed) with a user-only ACL and returns its path.</summary>
    public static string EnsureDirectory(string? root = null)
    {
        var path = Path.Combine(root ?? Path.GetTempPath(), "bc-dockyard");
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

    /// <summary>Deletes result files older than <see cref="StaleAfter"/>. Never throws.</summary>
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

        return deleted;
    }
}

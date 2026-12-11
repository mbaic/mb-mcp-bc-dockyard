using System.Diagnostics;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>
/// Environment of the Windows PowerShell 5.1 child. When the client was started from PowerShell 7, PSModulePath still lists
/// PowerShell 7's module folders (they come first), so a different BcContainerHelper could load than the one the user manages in 5.1.
/// PowerShell 7 itself removes them only for a powershell.exe it starts directly (about_PSModulePath), so we do the same (N2).
/// </summary>
public static class ChildEnvironment
{
    // PSModulePath of powershell.exe always uses ';' (this server runs on Windows only).
    private const char Separator = ';';

    /// <summary>The module folders of PowerShell 7 for this user and machine.</summary>
    public static IReadOnlyList<string> PowerShell7ModuleFolders()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new[]
        {
            Path.Combine(documents, "PowerShell", "Modules"),
            Path.Combine(programFiles, "PowerShell", "Modules"),
            Path.Combine(programFiles, "PowerShell", "7", "Modules"),
        };
    }

    /// <summary>Removes the given folders from a PSModulePath value; every other entry keeps its place.</summary>
    public static string RemoveFolders(string? psModulePath, IEnumerable<string> folders)
    {
        var remove = folders.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = (psModulePath ?? string.Empty)
            .Split(Separator, StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => !remove.Contains(Normalize(entry)));
        return string.Join(Separator, kept);
    }

    /// <summary>Call on every ProcessStartInfo that starts powershell.exe.</summary>
    public static void RemovePowerShell7Modules(ProcessStartInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.Environment.TryGetValue("PSModulePath", out var current))
        {
            info.Environment["PSModulePath"] = RemoveFolders(current, PowerShell7ModuleFolders());
        }
    }

    private static string Normalize(string folder) => folder.Trim().TrimEnd('\\', '/');
}

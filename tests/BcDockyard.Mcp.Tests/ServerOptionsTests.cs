using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.Tests.Support;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Tests;

public class ServerOptionsTests
{
    [Fact]
    public void Defaults_match_the_plan()
    {
        var options = TestPaths.Options();

        Assert.Equal(PowerShellMode.Auto, options.Mode);
        Assert.Equal("default", options.DefaultTenant);
        Assert.Equal(TimeSpan.FromSeconds(120), options.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(1800), options.JobTimeout);
        Assert.Equal(2, options.MaxParallel);
        Assert.Equal(LogLevel.Information, options.LogLevel);
        Assert.Equal(30, options.RateLimitPerMinute);
        Assert.Null(options.PwshPath);
    }

    [Theory]
    [InlineData("auto", PowerShellMode.Auto)]
    [InlineData("PWSH", PowerShellMode.Pwsh)]
    [InlineData("powershell", PowerShellMode.Powershell)]
    public void Powershell_mode_is_parsed_case_insensitively(string value, PowerShellMode expected)
    {
        var options = TestPaths.Options(v => v["BCDOCKYARD_POWERSHELL"] = value);

        Assert.Equal(expected, options.Mode);
    }

    [Fact]
    public void Invalid_values_fail_fast_and_every_problem_is_listed()
    {
        var ex = Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v =>
        {
            v["BCDOCKYARD_POWERSHELL"] = "bash";
            v["BCDOCKYARD_TIMEOUT_SECONDS"] = "0";
            v["BCDOCKYARD_MAX_PARALLEL"] = "many";
            v["BCDOCKYARD_DEFAULT_TENANT"] = "bad tenant!";
            v["BCDOCKYARD_LOG_LEVEL"] = "loud";
        }));

        Assert.Contains("BCDOCKYARD_POWERSHELL", ex.Message);
        Assert.Contains("BCDOCKYARD_TIMEOUT_SECONDS", ex.Message);
        Assert.Contains("BCDOCKYARD_MAX_PARALLEL", ex.Message);
        Assert.Contains("BCDOCKYARD_DEFAULT_TENANT", ex.Message);
        Assert.Contains("BCDOCKYARD_LOG_LEVEL", ex.Message);
    }

    [Fact]
    public void Missing_module_folder_is_a_startup_error()
    {
        var empty = TestPaths.NewTempDirectory();

        var ex = Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_MODULE_PATH"] = empty));

        Assert.Contains("BcDockyard.psd1", ex.Message);
    }

    [Fact]
    public void Relative_paths_are_rejected()
    {
        Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_MODULE_PATH"] = "ps"));
        Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_DATA_PATH"] = "data"));
    }

    [Fact]
    public void Explicit_pwsh_path_must_exist()
    {
        Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_PWSH_PATH"] = Path.Combine(Path.GetTempPath(), "no-such-pwsh.exe")));
    }
}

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

        Assert.Equal("default", ServerOptions.DefaultTenant);
        Assert.Equal(TimeSpan.FromSeconds(20), options.JobWait);
        Assert.Equal(TimeSpan.FromSeconds(120), options.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(600), options.PreviewTimeout);
        Assert.Equal(TimeSpan.FromSeconds(1800), options.JobTimeout);
        Assert.Equal(2, options.MaxParallel);
        Assert.Equal(LogLevel.Information, options.LogLevel);
        Assert.Equal(30, options.RateLimitPerMinute);
        Assert.Null(options.PowerShellPath);
    }

    [Fact]
    public void Invalid_values_fail_fast_and_every_problem_is_listed()
    {
        var ex = Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v =>
        {
            v["BCDOCKYARD_JOB_TIMEOUT_SECONDS"] = "0";
            v["BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS"] = "99";
            v["BCDOCKYARD_LOG_LEVEL"] = "loud";
        }));

        Assert.Contains("BCDOCKYARD_JOB_TIMEOUT_SECONDS", ex.Message);
        Assert.Contains("BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS", ex.Message);
        Assert.Contains("BCDOCKYARD_LOG_LEVEL", ex.Message);
    }

    [Fact]
    public void Missing_module_folder_is_a_startup_error()
    {
        var empty = TestPaths.NewTempDirectory();

        var ex = Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_TESTONLY_MODULE_PATH"] = empty));

        Assert.Contains("BcDockyard.psd1", ex.Message);
    }

    [Fact]
    public void Removed_settings_are_ignored()
    {
        var options = TestPaths.Options(v =>
        {
            v["BCDOCKYARD_DEFAULT_TENANT"] = "bad tenant!";
            v["BCDOCKYARD_RATE_LIMIT_PER_MINUTE"] = "many";
        });

        Assert.Equal(30, options.RateLimitPerMinute);
    }

    [Fact]
    public void Test_only_PowerShell_path_must_exist()
    {
        Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_TESTONLY_POWERSHELL_PATH"] = Path.Combine(Path.GetTempPath(), "no-such-pwsh.exe")));
    }

    [Fact]
    public void The_removed_PowerShell_mode_settings_are_ignored()
    {
        // D59: Windows PowerShell 5.1 only; an old registration that still sets these must keep starting.
        var options = TestPaths.Options(v =>
        {
            v["BCDOCKYARD_POWERSHELL"] = "bash";
            v["BCDOCKYARD_PWSH_PATH"] = "relative-pwsh";
        });

        Assert.Null(options.PowerShellPath);
    }

    [Theory]
    [InlineData("\\foo")]
    [InlineData("C:foo")]
    [InlineData("docker.exe")]
    public void The_docker_path_must_be_fully_qualified(string value)
    {
        // Path.IsPathRooted accepts "\foo" and "C:foo" (drive-relative); neither is an absolute path (C9).
        var ex = Assert.Throws<ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_DOCKER_PATH"] = value));

        Assert.Contains("BCDOCKYARD_DOCKER_PATH", ex.Message);
    }

    [Fact]
    public void The_test_build_is_the_one_that_carries_the_test_hooks()
    {
        // Run the tests with -p:BcDockyardTestHooks=true (CLAUDE.md); without it the server has no test-only variables.
        Assert.True(ServerOptions.TestHooksCompiledIn, "Build with -p:BcDockyardTestHooks=true before running the tests.");
    }

    [Fact]
    public void The_removed_data_timeout_and_parallel_settings_are_ignored_and_the_data_folder_is_fixed()
    {
        // D60: old registrations that still set them keep starting; the data folder (audit and locks) is always under LocalAppData.
        var localAppData = TestPaths.NewTempDirectory();
        var variables = new Dictionary<string, string?>
        {
            ["BCDOCKYARD_DATA_PATH"] = "relative",
            ["BCDOCKYARD_MODULE_PATH"] = "relative",
            ["BCDOCKYARD_MAX_PARALLEL"] = "many",
            ["BCDOCKYARD_TIMEOUT_SECONDS"] = "0",
            ["BCDOCKYARD_DOCKER_PATH"] = TestPaths.FakeDocker,
        };

        var options = ServerOptions.Load(name => variables.TryGetValue(name, out var v) ? v : null, AppContext.BaseDirectory, localAppData);

        Assert.Equal(Path.Combine(localAppData, "bc-dockyard"), options.DataPath);
        Assert.Equal(Path.Combine(localAppData, "bc-dockyard", "locks"), options.LockPath);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "ps"), options.ModulePath);
        Assert.Equal(2, options.MaxParallel);
        Assert.Equal(TimeSpan.FromSeconds(120), options.Timeout);
    }

    [Fact]
    public void The_test_only_timeout_shortens_both_the_read_only_and_the_preview_limit()
    {
        var options = TestPaths.Options(v => v["BCDOCKYARD_TESTONLY_TIMEOUT_SECONDS"] = "7");

        Assert.Equal(TimeSpan.FromSeconds(7), options.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(7), options.PreviewTimeout);
    }
}

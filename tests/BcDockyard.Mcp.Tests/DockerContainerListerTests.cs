using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Tests.Support;
using BcDockyard.Mcp.Tools;

namespace BcDockyard.Mcp.Tests;

public class DockerContainerListerTests
{
    private sealed class FakeLauncher : IProcessLauncher
    {
        public ProcessOutput Output { get; init; } = new(0, string.Empty, string.Empty, false);

        public string? Executable;
        public IReadOnlyList<string>? Arguments;

        public Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Executable = executable;
            Arguments = arguments;
            return Task.FromResult(Output);
        }
    }

    [Fact]
    public async Task Names_are_parsed_and_docker_is_called_with_an_argument_list_without_PowerShell()
    {
        var launcher = new FakeLauncher { Output = new ProcessOutput(0, "bcdev\r\nbctest\r\n\r\n", string.Empty, false) };

        var names = await new DockerContainerLister(launcher, TestPaths.Options()).ListNamesAsync(default);

        Assert.Equal(new[] { "bcdev", "bctest" }, names);
        Assert.Equal(TestPaths.Options().DockerPath, launcher.Executable);
        Assert.Equal(new[] { "ps", "-a", "--filter", "label=nav", "--format", "{{.Names}}" }, launcher.Arguments);
    }

    [Fact]
    public async Task Empty_output_is_an_empty_list_not_unknown()
    {
        var names = await new DockerContainerLister(new FakeLauncher(), TestPaths.Options()).ListNamesAsync(default);

        Assert.NotNull(names);
        Assert.Empty(names);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, true)]
    public async Task Failure_or_timeout_is_unknown(int exitCode, bool timedOut)
    {
        var launcher = new FakeLauncher { Output = new ProcessOutput(exitCode, "x", "daemon not running", timedOut) };

        Assert.Null(await new DockerContainerLister(launcher, TestPaths.Options()).ListNamesAsync(default));
    }

    private static string NewDockerFile()
    {
        var path = Path.Combine(TestPaths.NewTempDirectory(), OperatingSystem.IsWindows() ? "docker.exe" : "docker");
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public async Task The_configured_docker_path_is_the_one_that_is_started()
    {
        var path = NewDockerFile();
        var launcher = new FakeLauncher();
        var options = TestPaths.Options(v => v["BCDOCKYARD_DOCKER_PATH"] = path);

        await new DockerContainerLister(launcher, options).ListNamesAsync(default);

        Assert.Equal(path, options.DockerPath);
        Assert.Equal(path, launcher.Executable);
    }

    [Fact]
    public void Without_the_variable_docker_is_resolved_from_PATH_to_its_full_path()
    {
        var path = NewDockerFile();
        var options = TestPaths.Options(v =>
        {
            v["BCDOCKYARD_DOCKER_PATH"] = null;
            v["PATH"] = Path.Combine(Path.GetTempPath(), "bcd-nowhere") + Path.PathSeparator + Path.GetDirectoryName(path);
        });

        Assert.Equal(path, options.DockerPath);
        Assert.True(Path.IsPathRooted(options.DockerPath));
    }

    [Fact]
    public async Task Docker_not_found_means_unknown_and_nothing_is_started()
    {
        var launcher = new FakeLauncher();
        var options = TestPaths.Options(v =>
        {
            v["BCDOCKYARD_DOCKER_PATH"] = null;
            v["PATH"] = TestPaths.NewTempDirectory();
        });

        Assert.Null(options.DockerPath);
        Assert.Null(await new DockerContainerLister(launcher, options).ListNamesAsync(default));
        Assert.Null(launcher.Executable);
    }

    [Fact]
    public void A_relative_PATH_entry_is_never_used()
    {
        var dir = TestPaths.NewTempDirectory();
        File.WriteAllText(Path.Combine(dir, OperatingSystem.IsWindows() ? "docker.exe" : "docker"), "x");
        var previous = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(dir);

            Assert.Null(DockerLocator.FindOnPath("."));
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }
    }

    [Theory]
    [InlineData("docker")]
    [InlineData("docker.exe")]
    [InlineData("relative/docker")]
    public void The_variable_must_be_an_absolute_path(string value)
    {
        var ex = Assert.Throws<BcDockyard.Mcp.Options.ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_DOCKER_PATH"] = value));

        Assert.Contains("BCDOCKYARD_DOCKER_PATH", ex.Message);
    }

    [Fact]
    public void The_variable_must_point_to_an_existing_file()
    {
        var missing = Path.Combine(TestPaths.NewTempDirectory(), "docker.exe");

        Assert.Throws<BcDockyard.Mcp.Options.ServerOptionsException>(() => TestPaths.Options(v => v["BCDOCKYARD_DOCKER_PATH"] = missing));
    }

    [PowerShellFact]
    public async Task The_resolved_path_is_logged_to_stderr_at_startup()
    {
        await using var server = await ServerHarness.StartAsync("list");

        // Stderr lines arrive asynchronously: wait for the line instead of racing the reader.
        var found = false;
        for (var i = 0; i < 100 && !found; i++)
        {
            lock (server.StdErr)
            {
                found = server.StdErr.Any(line => line.Contains("docker resolved to") && line.Contains(TestPaths.FakeDocker, StringComparison.OrdinalIgnoreCase));
            }

            if (!found)
            {
                await Task.Delay(100);
            }
        }

        Assert.True(found, "the resolved docker path was not logged to stderr");
    }
}

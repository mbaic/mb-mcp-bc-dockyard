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

    [Fact]
    public async Task The_docker_path_is_configurable()
    {
        var path = Path.Combine(Path.GetTempPath(), "somewhere", "docker.exe");
        var launcher = new FakeLauncher();

        await new DockerContainerLister(launcher, TestPaths.Options(v => v["BCDOCKYARD_DOCKER_PATH"] = path)).ListNamesAsync(default);

        Assert.Equal(path, launcher.Executable);
    }
}

using System.Runtime.InteropServices;
using Talewright.Cli;

namespace Talewright.Cli.Tests;

public sealed class NativeHostLauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"talewright-launch-assets-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Debugger_accepts_player_assets_in_the_shared_publish_directory(bool bundled)
    {
        CreateInstallation(bundled);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Cancellation at process startup proves that both asset checks passed without launching a window.
        Assert.Throws<OperationCanceledException>(() => Launch(cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Debugger_rejects_missing_player_css_in_the_source_or_bundled_host(bool bundled)
    {
        CreateInstallation(bundled);
        var asset = Path.Combine(bundled ? "debug-host" : "", "publish-assets/player/talewright.css");
        File.Delete(Path.Combine(_root, asset));

        var error = Assert.Throws<FileNotFoundException>(() => Launch(CancellationToken.None));

        Assert.Contains($"Installed debugger asset '{asset}' is missing", error.Message);
        Assert.Contains("Reinstall the Talewright CLI.", error.Message);
    }

    [Fact]
    public void Dotnet_host_resolution_skips_relative_host_working_directory_and_non_executable_path_entries()
    {
        var installation = Path.Combine(_root, "installation");
        var nonExecutable = Path.Combine(_root, "non-executable");
        var runtime = Path.Combine(_root, "runtime");
        var hostName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var workingDirectoryHost = Path.Combine(installation, hostName);
        var nonExecutableHost = Path.Combine(nonExecutable, hostName);
        var pathHost = Path.Combine(runtime, hostName);
        Directory.CreateDirectory(installation);
        Directory.CreateDirectory(runtime);
        File.WriteAllText(workingDirectoryHost, "not a host");
        File.WriteAllText(pathHost, "not a host");
        var pathEntries = new List<string> { installation };
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(nonExecutable);
            File.WriteAllText(nonExecutableHost, "not a host");
            File.SetUnixFileMode(nonExecutableHost, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(pathHost, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            pathEntries.Add(nonExecutable);
        }
        pathEntries.Add(runtime);
        var environment = new Dictionary<string, string?>
        {
            ["DOTNET_HOST_PATH"] = hostName,
            ["PATH"] = string.Join(Path.PathSeparator, pathEntries),
        };
        var platform = Platform(installation, environment);

        var resolved = NativeHostLauncher.ResolveDotnetHostPath(platform, installation);

        Assert.Equal(Path.GetFullPath(pathHost), resolved);
        Assert.NotEqual(Path.GetFullPath(workingDirectoryHost), resolved);
        Assert.True(Path.IsPathFullyQualified(resolved));
    }

    [Fact]
    public void Dotnet_host_resolution_uses_the_running_dotnet_host()
    {
        var installation = Path.Combine(_root, "installation");
        var runtimeHost = Path.Combine(_root, "runtime", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Directory.CreateDirectory(installation);
        Directory.CreateDirectory(Path.GetDirectoryName(runtimeHost)!);
        File.WriteAllText(runtimeHost, "not a host");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(runtimeHost, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var platform = Platform(installation, new Dictionary<string, string?>(), runtimeHost);

        var resolved = NativeHostLauncher.ResolveDotnetHostPath(platform, installation);

        Assert.Equal(Path.GetFullPath(runtimeHost), resolved);
    }

    [Fact]
    public void Dotnet_host_launch_skips_a_host_that_cannot_be_started()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var installation = Path.Combine(_root, "installation");
        var invalidHostDirectory = Path.Combine(_root, "invalid-host");
        var validHostDirectory = Path.Combine(_root, "valid-host");
        var hostName = "dotnet";
        Directory.CreateDirectory(installation);
        Directory.CreateDirectory(invalidHostDirectory);
        Directory.CreateDirectory(validHostDirectory);
        WriteAssets(installation, ["Talewright.Debugger.dll", "Talewright.Cli.runtimeconfig.json", "Talewright.Cli.deps.json",
            "debug-assets/index.html", "debug-assets/debugger.css", "publish-assets/player/talewright.css"]);
        var invalidHost = Path.Combine(invalidHostDirectory, hostName);
        File.WriteAllText(invalidHost, "#!/talewright-missing-interpreter\n");
        File.SetUnixFileMode(invalidHost, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var validHost = Path.Combine(validHostDirectory, hostName);
        File.WriteAllText(validHost, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(validHost, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = string.Join(Path.PathSeparator, invalidHostDirectory, validHostDirectory),
        };
        var platform = new NativeHostEnvironment(false, false, true, Architecture.X64, "test-runtime",
            installation, name => environment.GetValueOrDefault(name), () => true)
        {
            ProcessPath = null,
        };

        var result = NativeHostLauncher.Launch(NativeHostMode.Debugger, _root, TextWriter.Null, TextWriter.Null,
            CancellationToken.None, environment: platform);

        Assert.Equal(0, result);
    }

    [Fact]
    public void Dotnet_host_resolution_fails_clearly_when_no_absolute_host_is_found()
    {
        var installation = Path.Combine(_root, "installation");
        Directory.CreateDirectory(installation);
        File.WriteAllText(Path.Combine(installation, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "not a host");
        var platform = Platform(installation, new Dictionary<string, string?> { ["DOTNET_HOST_PATH"] = "dotnet" });

        var error = Assert.Throws<FileNotFoundException>(() =>
            NativeHostLauncher.ResolveDotnetHostPath(platform, installation));

        Assert.Contains("Set DOTNET_HOST_PATH to an absolute path", error.Message);
        Assert.Contains("dotnet is available on PATH", error.Message);
    }

    private static NativeHostEnvironment Platform(string installation, Dictionary<string, string?> environment,
        string? processPath = null) =>
        new(OperatingSystem.IsLinux(), OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
            Architecture.X64, "test-runtime", installation, name => environment.GetValueOrDefault(name), () => true)
        {
            ProcessPath = processPath,
        };

    private int Launch(CancellationToken cancellationToken) => NativeHostLauncher.Launch(
        NativeHostMode.Debugger, _root, TextWriter.Null, TextWriter.Null, cancellationToken,
        environment: new NativeHostEnvironment(false, true, false, Architecture.X64, "test-runtime",
            _root, name => name == "DOTNET_HOST_PATH"
                ? Environment.ProcessPath ?? throw new InvalidOperationException("The test process path is unavailable.")
                : null, () => true));

    private void CreateInstallation(bool bundled)
    {
        WriteAssets(_root, ["Talewright.Debugger.dll", "Talewright.Cli.runtimeconfig.json", "Talewright.Cli.deps.json"]);
        WriteAssets(_root, ["debug-assets/index.html", "debug-assets/debugger.css", "publish-assets/player/talewright.css"]);
        if (bundled)
        {
            var host = Path.Combine(_root, "debug-host");
            WriteAssets(host, ["Talewright.Debugger.exe", "Talewright.Debugger.dll",
                "Talewright.Debugger.runtimeconfig.json", "Talewright.Debugger.deps.json",
                "debug-assets/index.html", "debug-assets/debugger.css", "publish-assets/player/talewright.css"]);
        }
    }

    private static void WriteAssets(string root, string[] assets)
    {
        foreach (var asset in assets)
        {
            var path = Path.Combine(root, asset);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "test");
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

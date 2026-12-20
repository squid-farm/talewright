using System.Reflection;
using Talewright.Cli;

namespace Talewright.Cli.Tests;

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public void Version_prints_the_cli_assembly_informational_version(string option)
    {
        var version = typeof(CommandLine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Assert.NotNull(version);
        Assert.False(string.IsNullOrWhiteSpace(version.InformationalVersion));
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = CommandLine.Run([option], output, error);

        Assert.Equal(0, code);
        Assert.Equal(version.InformationalVersion + Environment.NewLine, output.ToString());
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void Root_help_lists_version_options()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = CommandLine.Run(["--help"], output, error);

        Assert.Equal(0, code);
        Assert.Contains("--version", output.ToString());
        Assert.Matches(@"(?<!-)-v(?:,|\s)", output.ToString());
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData(new[] { "unknown" }, "Unknown command")]
    [InlineData(new[] { "debug" }, "story-root")]
    [InlineData(new[] { "publish", "story", "--bogus" }, "bogus")]
    public void Human_invocation_errors_are_reported_by_spectre(string[] args, string expected)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = CommandLine.Run(args, output, error);

        Assert.Equal(2, code);
        Assert.Contains(expected, output.ToString() + error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(new[] { "validate", "--help" }, "Default: human")]
    [InlineData(new[] { "new", "--help" }, "Defaults to the current directory")]
    [InlineData(new[] { "publish", "--help" }, "Existing output needs confirmation or --force")]
    [InlineData(new[] { "publish", "--help" }, "Default: web")]
    [InlineData(new[] { "lint", "--help" }, "Override a lint rule severity")]
    [InlineData(new[] { "debug", "--help" }, "Preselect a scene in the Author Debugger")]
    [InlineData(new[] { "run", "--help" }, "Defaults to the current directory")]
    public void Command_help_includes_useful_argument_and_option_descriptions(string[] args, string expected)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, CommandLine.Run(args, output, error));
        var help = string.Join(' ', output.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(expected, help, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("--VERSION")]
    [InlineData("-V")]
    [InlineData("--version", "--bogus")]
    [InlineData("-v", "--bogus")]
    [InlineData("validate", "unused", "--version")]
    [InlineData("lint", "unused", "-v")]
    [InlineData("debug", "unused", "--version")]
    [InlineData("run", "unused", "--version")]
    [InlineData("new", "unused", "--version")]
    [InlineData("publish", "unused", "-v")]
    public void Invalid_version_invocations_are_rejected(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = CommandLine.Run(args, output, error);

        Assert.Equal(2, code);
        Assert.NotEmpty(output.ToString() + error.ToString());
    }
}

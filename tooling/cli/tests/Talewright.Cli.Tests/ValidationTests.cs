using System.Diagnostics;
using System.Text.Json;
using Talewright.Cli;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Cli.Tests;

public sealed class ValidationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"talewright-cli-{Guid.NewGuid():N}");

    public ValidationTests()
    {
        Directory.CreateDirectory(_root);
        var manifest = new ManifestFaker("cli", "CLI", "a") { Version = "1", Talemark = 2, BaseRuleset = "rpg" };
        manifest.Character("player", "Tester");
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), manifest.Build(trailingNewline: true));
        File.WriteAllText(Path.Combine(_root, "main.tale"), string.Join('\n',
            SceneFaker.Header("a"), "Hello.", DivertFaker.To("END")));
    }

    private (int Code, string Output, string Error) Run(params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(["validate", _root, .. options], output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void Valid_story_has_exact_json_contract()
    {
        var result = Run("--format", "json");
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        Assert.Equal("""{"schemaVersion":1,"success":true,"diagnostics":[]}""", result.Output.Trim());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Folder_above_former_source_count_file_and_total_limits_validates(bool json)
    {
        var comment = "// " + new string('x', 5 * 1024 * 1024) + "\n";
        for (var index = 0; index < 10; index++)
            File.WriteAllText(Path.Combine(_root, $"large-{index}.tale"), comment);
        for (var index = 0; index < 1_000; index++)
            File.WriteAllText(Path.Combine(_root, $"empty-{index}.tale"), "");
        var source = StorySource.FromDirectory(_root);
        Assert.True(source.Files.Count > 1_000);
        Assert.True(source.Files.Values.Sum(text => (long)System.Text.Encoding.UTF8.GetByteCount(text)) > 50L * 1024 * 1024);
        Assert.True(StoryCompiler.Compile(source).Success);
        var result = json ? Run("--format", "json", "--warnings-as-errors") : Run("--warnings-as-errors");
        Assert.Equal(0, result.Code);
        Assert.Contains("source-only estimate", result.Error);
        if (json)
            Assert.Equal("""{"schemaVersion":1,"success":true,"diagnostics":[]}""", result.Output.Trim());
    }

    [Theory]
    [InlineData("=== a\n-> unknown", "TW2002")]
    [InlineData("=== a\n{if player:hp}No.{/if}\n-> END", "TW2003")]
    [InlineData("=== a\n* missing label\n-> END", "TW1011")]
    [InlineData("=== a\nDead end.", "TW3002")]
    public void Compiler_diagnostics_match_library(string tale, string expectedCode)
    {
        File.WriteAllText(Path.Combine(_root, "main.tale"), tale);
        var expected = StoryCompiler.Compile(StorySource.FromDirectory(_root));
        var result = Run("--format", "json");
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(1, result.Code);
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        var diagnostics = json.RootElement.GetProperty("diagnostics").EnumerateArray().ToArray();
        Assert.Contains(diagnostics, d => d.GetProperty("code").GetString() == expectedCode);
        Assert.Equal(expected.Diagnostics.Count, diagnostics.Length);
        for (var i = 0; i < diagnostics.Length; i++)
        {
            var actual = diagnostics[i];
            var diagnostic = expected.Diagnostics[i];
            var expectedProperties = diagnostic.EndLocation is null
                ? new[] { "code", "column", "file", "line", "message", "severity" }
                : new[] { "code", "column", "endColumn", "endLine", "file", "line", "message", "severity" };
            Assert.Equal(expectedProperties, actual.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(diagnostic.Code, actual.GetProperty("code").GetString());
            Assert.Equal(diagnostic.Message, actual.GetProperty("message").GetString());
            Assert.Equal(diagnostic.Severity.ToString().ToLowerInvariant(), actual.GetProperty("severity").GetString());
            Assert.Equal(diagnostic.Location.File, actual.GetProperty("file").GetString());
            Assert.Equal(diagnostic.Location.Line, actual.GetProperty("line").GetInt32());
            Assert.Equal(diagnostic.Location.Column, actual.GetProperty("column").GetInt32());
            if (diagnostic.EndLocation is { } end)
            {
                Assert.Equal(end.Line, actual.GetProperty("endLine").GetInt32());
                Assert.Equal(end.Column, actual.GetProperty("endColumn").GetInt32());
            }
        }
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("lint")]
    public void Json_includes_compiler_unexpected_token_range(string command)
    {
        const string line = "  * [😀] (requires: true) -> END";
        File.WriteAllText(Path.Combine(_root, "main.tale"), $"=== a\n{line}\n");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run([command, _root, "--format", "json"], output, error);
        using var json = JsonDocument.Parse(output.ToString());
        var diagnostic = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "TW1001");

        Assert.Equal(1, code);
        Assert.Equal("Unexpected ':'.", diagnostic.GetProperty("message").GetString());
        Assert.Equal(2, diagnostic.GetProperty("line").GetInt32());
        Assert.Equal(line.IndexOf(':') + 1, diagnostic.GetProperty("column").GetInt32());
        Assert.Equal(2, diagnostic.GetProperty("endLine").GetInt32());
        Assert.Equal(line.IndexOf(':') + 2, diagnostic.GetProperty("endColumn").GetInt32());
    }

    [Fact]
    public void Warnings_succeed_unless_explicitly_rejected()
    {
        File.AppendAllText(Path.Combine(_root, "main.tale"), "\n=== unused\n-> END");
        Assert.Equal(0, Run().Code);
        var result = Run("--format", "json", "--warnings-as-errors");
        Assert.Equal(1, result.Code);
        Assert.Contains("\"severity\":\"warning\"", result.Output);
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("lint")]
    public void Human_diagnostics_escape_terminal_controls_without_changing_json(string command)
    {
        const string fileName = "main.tale";
        const string controls = "\u001B\u009B";
        File.WriteAllText(Path.Combine(_root, fileName), $"=== a\n* [Go] -> END {controls}");
        var expected = StoryCompiler.Compile(StorySource.FromDirectory(_root)).Diagnostics
            .Single(diagnostic => diagnostic.Message.Contains(controls, StringComparison.Ordinal));

        using var humanOutput = new StringWriter();
        using var humanError = new StringWriter();
        Assert.Equal(1, CommandLine.Run([command, _root], humanOutput, humanError));

        Assert.Contains(@"\u001B\u009B", humanOutput.ToString());
        var rendered = humanOutput.ToString();
        Assert.False(rendered.Contains(controls, StringComparison.Ordinal));

        using var jsonOutput = new StringWriter();
        using var jsonError = new StringWriter();
        Assert.Equal(1, CommandLine.Run([command, _root, "--format", "json"], jsonOutput, jsonError));
        using var json = JsonDocument.Parse(jsonOutput.ToString());
        var diagnostic = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("message").GetString() == expected.Message);
        Assert.Equal(fileName, diagnostic.GetProperty("file").GetString());
        Assert.Equal(expected.Message, diagnostic.GetProperty("message").GetString());
    }

    [Fact]
    public void Human_diagnostics_escape_embedded_linefeeds_but_keep_the_output_line_break()
    {
        using var output = new StringWriter();

        CommandLine.WriteHumanDiagnostic(output, "first\nsecond");

        Assert.Equal($"first\\u000Asecond{Environment.NewLine}", output.ToString());
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("lint")]
    public void Omitted_talemark_version_passes_without_diagnostics(string command)
    {
        var manifestPath = Path.Combine(_root, "story.talewright.yaml");
        File.WriteAllText(manifestPath,
            File.ReadAllText(manifestPath).Replace("  talemark: 2\n", "", StringComparison.Ordinal));

        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run([command, _root, "--format", "json", "--warnings-as-errors"], output, error);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Empty(json.RootElement.GetProperty("diagnostics").EnumerateArray());

        Assert.Equal(0, code);
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
    }

    [Theory]
    [InlineData("validate", false)]
    [InlineData("validate", true)]
    [InlineData("lint", false)]
    [InlineData("lint", true)]
    public void Unknown_configuration_keys_fail_with_error_severity(string command, bool warningsAsErrors)
    {
        File.AppendAllText(Path.Combine(_root, "story.talewright.yaml"), "unexpected: true\n");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var args = new List<string> { command, _root, "--format", "json" };
        if (warningsAsErrors) args.Add("--warnings-as-errors");
        var code = CommandLine.Run(args.ToArray(), output, error);
        using var json = JsonDocument.Parse(output.ToString());
        var diagnostic = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "TW4006");

        Assert.Equal(1, code);
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("error", diagnostic.GetProperty("severity").GetString());
        Assert.Equal("story.talewright.yaml", diagnostic.GetProperty("file").GetString());
        Assert.StartsWith("Unknown key 'unexpected'.", diagnostic.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hosting_advisory_is_stderr_only_and_does_not_fail_warnings_as_errors(bool json)
    {
        var images = Directory.CreateDirectory(Path.Combine(_root, "images")).FullName;
        for (var index = 0; index < 1001; index++)
            File.WriteAllBytes(Path.Combine(images, $"image-{index}.png"), []);

        var result = json ? Run("--format", "json", "--warnings-as-errors") : Run("--warnings-as-errors");
        Assert.Equal(0, result.Code);
        Assert.Contains("source-only estimate", result.Error);
        Assert.Contains("1003 files", result.Error);
        Assert.Contains("Advisory only", result.Error);
        if (json)
            Assert.Equal("""{"schemaVersion":1,"success":true,"diagnostics":[]}""", result.Output.Trim());
        else
            Assert.DoesNotContain("hosting", result.Output);
    }

    [Theory]
    [InlineData("""{image("maps/old_map-v2.png", "Map")}""", null, 0)]
    [InlineData("""{image("maps/old_map-v2", "Map")}""", "TW2013", 0)]
    [InlineData("""{image("maps/old_map-v2")}""", "TW2013,TW2014", 0)]
    [InlineData("""{image("maps/old_map-v2.png", "")}""", "TW2014", 0)]
    [InlineData("""{image("maps/old_map-v2.png", "  ")}""", "TW2014", 0)]
    [InlineData("""{image("missing.png", "Map")}""", "TW2012", 1)]
    [InlineData("""{image("maps/Old_map-v2.png", "Map")}""", "TW2012", 1)]
    [InlineData("""{image("../map.png", "Map")}""", "TW2010", 1)]
    [InlineData("""{image("maps\\map.png", "Map")}""", "TW2010", 1)]
    [InlineData("""{image("map.bmp", "Map")}""", "TW2011", 1)]
    [InlineData("""{image("missing.png",)}""", "TW1014", 1)]
    public void Image_validation_matches_compiler_messages_severities_positions_and_exit_codes(string call, string? codes, int exitCode)
    {
        Directory.CreateDirectory(Path.Combine(_root, "images/maps"));
        // Lookup checks catalogue entries, not image byte contents.
        File.WriteAllBytes(Path.Combine(_root, "images/maps/old_map-v2.png"), []);
        File.WriteAllBytes(Path.Combine(_root, "images/maps/old_map-v2.jpg"), []);
        File.WriteAllText(Path.Combine(_root, "main.tale"), $"=== a\r\n  > player: 🦑 {call}\r\n-> END");
        var expected = StoryCompiler.Compile(StorySource.FromDirectory(_root));
        var result = Run("--format", "json");
        Assert.Equal(exitCode, result.Code);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(exitCode == 0, json.RootElement.GetProperty("success").GetBoolean());
        var actual = json.RootElement.GetProperty("diagnostics").EnumerateArray().ToArray();
        Assert.Equal(codes?.Split(',') ?? [], actual.Select(diagnostic => diagnostic.GetProperty("code").GetString()));
        Assert.Equal(expected.Diagnostics.Count, actual.Length);
        for (var index = 0; index < actual.Length; index++)
        {
            var diagnostic = expected.Diagnostics[index];
            Assert.Equal(diagnostic.Message, actual[index].GetProperty("message").GetString());
            Assert.Equal(diagnostic.Severity.ToString().ToLowerInvariant(), actual[index].GetProperty("severity").GetString());
            Assert.Equal("main.tale", actual[index].GetProperty("file").GetString());
            Assert.Equal(diagnostic.Location.Line, actual[index].GetProperty("line").GetInt32());
            Assert.Equal(diagnostic.Location.Column, actual[index].GetProperty("column").GetInt32());
            if (diagnostic.Code.StartsWith("TW201", StringComparison.Ordinal))
                Assert.Equal(23, diagnostic.Location.Column);
        }
        if (exitCode == 0 && actual.Length > 0)
            Assert.Equal(1, Run("--warnings-as-errors").Code);
        var text = Run();
        Assert.Equal(exitCode, text.Code);
        if (codes is not null) Assert.Contains(codes.Split(',')[0], text.Output);
    }

    [Fact]
    public void Missing_manifest_is_a_compiler_error()
    {
        File.Delete(Path.Combine(_root, "story.talewright.yaml"));
        var result = Run("--format", "json");
        Assert.Equal(1, result.Code);
        Assert.Contains("TW4002", result.Output);
    }

    [Theory]
    [InlineData("~ var:weather = \"stormy\"", 0)]
    [InlineData("~ var:weather = 3", 1)]
    [InlineData("~ var:weather += \"stormy\"", 1)]
    public void Explicit_text_validation_uses_existing_exit_and_diagnostic_contract(string effect, int exit)
    {
        File.AppendAllText(Path.Combine(_root, "story.talewright.yaml"), "vars:\n  weather: \"sunny\"\n");
        File.WriteAllText(Path.Combine(_root, "main.tale"), $"=== a\n{effect}\n{{var:weather}}\n-> END");
        var result = Run("--format", "json");
        Assert.Equal(exit, result.Code);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(exit == 0, json.RootElement.GetProperty("success").GetBoolean());
        if (exit != 0)
            Assert.Contains(json.RootElement.GetProperty("diagnostics").EnumerateArray(),
                diagnostic => diagnostic.GetProperty("code").GetString() == "TW2003");
    }

    [Fact]
    public void Missing_directory_is_an_explicit_operational_error()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CommandLine.Run(["validate", Path.Combine(_root, "missing"), "--format", "json"], output, error));
        using var json = JsonDocument.Parse(output.ToString());
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("TWCLI002", json.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--format")]
    [InlineData("--format", "xml")]
    [InlineData("second-root")]
    public void Invalid_arguments_do_not_look_successful(params string[] options)
    {
        var result = Run(options);
        Assert.Equal(2, result.Code);
        Assert.NotEmpty(result.Error + result.Output);
    }

    [Fact]
    public async Task Executable_entry_point_returns_exit_code_and_json()
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(CommandLine).Assembly.Location);
        start.ArgumentList.Add("validate");
        start.ArgumentList.Add(_root);
        start.ArgumentList.Add("--format");
        start.ArgumentList.Add("json");
        start.ArgumentList.Add("--non-interactive");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        using var json = JsonDocument.Parse(await output);
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Empty(await error);
    }

    [Theory]
    [InlineData("--help", "", "validate")]
    [InlineData("validate", "--help", "--warnings-as-errors")]
    [InlineData("publish", "--help", "--all-in-one")]
    [InlineData("--help", "", "--non-interactive")]
    [InlineData("validate", "--help", "--non-interactive")]
    [InlineData("publish", "--help", "--non-interactive")]
    [InlineData("debug", "--help", "--non-interactive")]
    [InlineData("run", "--help", "--non-interactive")]
    public void Framework_help_describes_commands_and_options(string first, string second, string expected)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var args = second.Length == 0 ? new[] { first } : new[] { first, second };
        Assert.Equal(0, CommandLine.Run(args, output, error));
        Assert.Contains(expected, output.ToString());
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("--format", "json", "--bogus")]
    [InlineData("--bogus", "--format=json")]
    public void Framework_parse_errors_keep_machine_readable_failure_contract(params string[] options)
    {
        var result = Run(options);
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("TWCLI001", json.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("bogus", json.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void Format_after_option_terminator_does_not_enable_json()
    {
        var result = Run("--", "--format=json");
        Assert.Equal(0, result.Code);
        Assert.Contains("Validation succeeded.", result.Output);
        Assert.Empty(result.Error);
    }

    [Fact]
    public void Framework_equals_syntax_preserves_json_output()
    {
        var result = Run("--format=json");
        Assert.Equal(0, result.Code);
        Assert.Equal("""{"schemaVersion":1,"success":true,"diagnostics":[]}""", result.Output.Trim());
        Assert.Empty(result.Error);
    }

    [Theory]
    [InlineData("--non-interactive", "--format", "json")]
    [InlineData("--format=json", "--non-interactive")]
    [InlineData("--non-interactive", "--bogus", "--format=json")]
    [InlineData("--bogus", "--format=json", "--non-interactive")]
    public void Noninteractive_validation_preserves_exact_json_and_parse_errors(params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(["validate", _root, .. options], output, error,
            new CliInput(new UnreadableInput(), false, false));
        using var json = JsonDocument.Parse(output.ToString());
        var invalid = options.Contains("--bogus");
        Assert.Equal(invalid ? 2 : 0, code);
        Assert.Equal(!invalid, json.RootElement.GetProperty("success").GetBoolean());
        if (invalid)
        {
            Assert.Equal("TWCLI001", json.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        else
        {
            Assert.Equal("""{"schemaVersion":1,"success":true,"diagnostics":[]}""", output.ToString().Trim());
        }
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void Noninteractive_does_not_change_compiler_diagnostics_or_warnings_policy()
    {
        File.AppendAllText(Path.Combine(_root, "main.tale"), "\n=== unused\n-> END");
        Assert.Equal(Run("--format=json"), Run("--format=json", "--non-interactive"));
        Assert.Equal(Run("--warnings-as-errors", "--format=json"),
            Run("--non-interactive", "--warnings-as-errors", "--format=json"));
        File.WriteAllText(Path.Combine(_root, "main.tale"), "=== a\n-> missing");
        Assert.Equal(Run("--format=json"), Run("--format=json", "--non-interactive"));
        Assert.Equal(Run(), Run("--non-interactive"));
        Directory.Delete(_root, recursive: true);
        Assert.Equal(Run("--format=json"), Run("--format=json", "--non-interactive"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Debug_accepts_shared_option_without_changing_launch_validation()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CommandLine.Run(["debug", Path.Combine(_root, "missing"), "--non-interactive"],
            output, error, new CliInput(new UnreadableInput(), false, false)));
        Assert.Contains("TWCLI002", error.ToString());
        Assert.Contains("does not exist", error.ToString());
        Assert.Empty(output.ToString());
    }

    [Theory]
    [InlineData("--non-interactiv")]
    [InlineData("--Non-Interactive")]
    [InlineData("--non-interactive", "--bogus")]
    [InlineData("--non-interactive", "--force")]
    public void Shared_option_preserves_strict_parsing(params string[] options)
    {
        var result = Run(options);
        Assert.Equal(2, result.Code);
        Assert.NotEmpty(result.Error + result.Output);
    }

    [Fact]
    public void Shared_option_after_terminator_is_not_reinterpreted()
    {
        Assert.Equal(Run("--", "--non-interactive"), Run("--", "--format=json"));
    }

    private sealed class UnreadableInput : TextReader
    {
        public override string? ReadLine() => throw new InvalidOperationException("Validation/debug must not read input.");
    }

    [Fact]
    public void Unknown_command_remains_an_invocation_failure()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CommandLine.Run(["unknown", "--non-interactive"], output, error,
            new CliInput(new UnreadableInput(), false, false)));
        Assert.Contains("Unknown command", output.ToString() + error.ToString());
    }

    [Fact]
    public async Task Executable_entry_point_shows_root_help_without_arguments()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(typeof(CommandLine).Assembly.Location);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Equal(0, process.ExitCode);
        Assert.Contains("COMMANDS:", await output);
        Assert.Contains("validate", await output);
        Assert.Empty(await error);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

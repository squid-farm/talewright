using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;

namespace Talewright.Cli;

public static class CommandLine
{
    public static int Run(string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default)
        => Run(args, output, error, new CliInput(Console.In, Console.IsInputRedirected,
            Console.IsOutputRedirected || !ReferenceEquals(output, Console.Out),
            Console.IsErrorRedirected || !ReferenceEquals(error, Console.Error)),
            cancellationToken: cancellationToken);

    internal static int Run(string[] args, TextWriter output, TextWriter error, CliInput input,
        PublishCommand.Operations? publication = null, NativeHostLauncher.Operations? nativeLaunch = null,
        CancellationToken cancellationToken = default)
    {
        var appArgs = args.Length == 0 ? ["--help"] : args;

        // Spectre's version shortcut otherwise ignores extra arguments and case sensitivity.
        if ((appArgs[0].Equals("--version", StringComparison.OrdinalIgnoreCase) ||
             appArgs[0].Equals("-v", StringComparison.OrdinalIgnoreCase)) &&
            (appArgs.Length != 1 || appArgs[0] is not ("--version" or "-v")))
        {
            return Failure(CliDiagnosticCodes.InvalidCommandOrOptions, "Use 'talewright --version' or 'talewright -v' without other arguments.",
                false, output, error);
        }

        var app = CreateApp(output, error, input, publication, nativeLaunch, true);
        try
        {
            return app.Run(appArgs, cancellationToken);
        }
        catch (CommandParseException ex)
        {
            return ReportInvocationFailure(appArgs, ex.Message, output, error,
                () => RunWithSpectreErrors(() => CreateApp(output, error, input, publication, nativeLaunch, false)
                    .Run(appArgs, cancellationToken)));
        }
        catch (CommandRuntimeException ex)
        {
            return ReportInvocationFailure(appArgs, ex.Message, output, error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine("Canceled.");
            return 130;
        }
    }

    private static CommandApp CreateApp(TextWriter output, TextWriter error, CliInput input,
        PublishCommand.Operations? publication, NativeHostLauncher.Operations? nativeLaunch, bool propagateExceptions)
    {
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("talewright");
            var version = typeof(CommandLine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? throw new InvalidOperationException("The CLI assembly has no informational version.");
            config.SetApplicationVersion(Markup.Escape(version));
            config.CaseSensitivity(CaseSensitivity.All);
            config.UseStrictParsing();
            if (propagateExceptions)
            {
                config.PropagateExceptions();
            }
            config.SetHelpProvider(new CliHelpProvider(config.Settings));
            config.ConfigureConsole(AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(output),
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
            }));
            var writers = new CommandWriters(output, error, input, publication ?? PublishCommand.Operations.Default)
            {
                NativeLaunch = nativeLaunch ?? NativeHostLauncher.Operations.Default,
            };
            config.AddCommand<ValidateCommand>("validate")
                .WithDescription("Validate a story folder with stable human or JSON diagnostics.")
                .WithData(writers);
            config.AddCommand<LintCommand>("lint")
                .WithDescription("Check a story with configurable Talemark-aware lint rules.")
                .WithData(writers);
            config.AddCommand<NewStoryCommand>("new")
                .WithDescription("Create a runnable starter story folder.")
                .WithData(writers);
            config.AddCommand<PublishCommand>("publish")
                .WithDescription("Publish a validated story archive or complete deployable game.")
                .WithData(writers);
            config.AddCommand<DebugCommand>("debug")
                .WithDescription("Open the local native author workbench for a story folder.")
                .WithData(writers);
            config.AddCommand<RunCommand>("run")
                .WithDescription("Play a story folder in a native window.")
                .WithData(writers);
        });
        return app;
    }

    private static int ReportInvocationFailure(string[] args, string message, TextWriter output, TextWriter error,
        Func<int>? reportHumanError = null)
    {
        // A failed strict parse does not expose settings. Let Spectre recover the
        // diagnostic format without interpreting option spellings a second way.
        var failure = new InvocationFailure(message, output, error);
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.CaseSensitivity(CaseSensitivity.All);
            config.AddCommand<InvocationFailureCommand>("validate")
                .WithData(failure);
            config.AddCommand<InvocationFailureCommand>("lint")
                .WithData(failure);
        });
        try
        {
            var result = app.Run(args);
            return failure.Json ? result : reportHumanError?.Invoke()
                ?? Failure(CliDiagnosticCodes.InvalidCommandOrOptions, message, false, output, error);
        }
        catch (Exception ex) when (ex is CommandParseException or CommandRuntimeException)
        {
            if (reportHumanError is not null)
            {
                return reportHumanError();
            }
            return Failure(CliDiagnosticCodes.InvalidCommandOrOptions, message, false, output, error);
        }
    }

    private static int RunWithSpectreErrors(Func<int> run)
    {
        var exitCode = run();
        return exitCode == -1 ? 2 : exitCode;
    }

    internal static int Failure(string code, string message, bool json, TextWriter output, TextWriter error)
    {
        if (json)
        {
            WriteJson(new ValidationOutput(1, false, [], new ErrorOutput(code, message)), output);
        }
        else
        {
            error.WriteLine(EscapeTerminalControls($"{code}: {message}"));
        }

        return 2;
    }

    internal static void WriteHumanDiagnostic(TextWriter output, string diagnostic) =>
        output.WriteLine(EscapeTerminalControls(diagnostic));

    private static string EscapeTerminalControls(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character != '\n' &&
                (character <= '\u001F' || character is >= '\u007F' and <= '\u009F'))
            {
                result.Append("\\u")
                    .Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
            }
            else
            {
                result.Append(character);
            }
        }

        return result.ToString();
    }

    internal static void WriteJson(ValidationOutput result, TextWriter output) =>
        output.WriteLine(JsonSerializer.Serialize(result, CliJsonContext.Default.ValidationOutput));
}

internal sealed record CliInput(TextReader Reader, bool IsInputRedirected, bool IsOutputRedirected,
    bool IsErrorRedirected = false)
{
    public bool IsInteractive => !IsInputRedirected && !IsOutputRedirected && !IsErrorRedirected;
}

internal sealed record CommandWriters(TextWriter Output, TextWriter Error, CliInput Input,
    PublishCommand.Operations Publication)
{
    public NativeHostLauncher.Operations NativeLaunch { get; init; } = NativeHostLauncher.Operations.Default;
}

public abstract class CliSettings : CommandSettings
{
    internal const string NonInteractiveDescription = "Never prompt; does not imply --force or change validation/output.";

    [CommandOption("--non-interactive")]
    [Description(NonInteractiveDescription)]
    public bool NonInteractive { get; set; }
}

internal sealed class CliHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        if (command is null)
        {
            yield return new Text($"\nAll commands accept --non-interactive after the command name.\n{CliSettings.NonInteractiveDescription}\n");
        }
    }
}

public sealed class ValidationSettings : CliSettings
{
    [CommandArgument(0, "<story-root>")]
    [Description("Story folder containing story.talewright.yaml.")]
    public string Root { get; set; } = "";

    [CommandOption("--format <FORMAT>")]
    [DefaultValue("human")]
    [Description("Output human-readable diagnostics or JSON. Default: human.")]
    public string Format { get; set; } = "human";

    [CommandOption("--warnings-as-errors")]
    [Description("Fail when any compiler warning is reported; warnings pass by default.")]
    public bool WarningsAsErrors { get; set; }

    public override ValidationResult Validate() => Format is "human" or "json"
        ? ValidationResult.Success() : ValidationResult.Error("--format requires 'human' or 'json'.");
}

public sealed class ValidateCommand : Command<ValidationSettings>
{
    public override int Execute(CommandContext context, ValidationSettings settings, CancellationToken cancellationToken)
    {
        var writers = (CommandWriters)context.Data!;
        var json = settings.Format == "json";
        StorySource source;
        try
        {
            source = StorySource.FromDirectory(settings.Root);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return CommandLine.Failure(CliDiagnosticCodes.IoFailure, $"Couldn't read story '{settings.Root}': {ex.Message}", json, writers.Output, writers.Error);
        }

        var result = StoryCompiler.Compile(source);
        try
        {
            WebHostingSize.Estimate(source, settings.Root).WriteWarning(writers.Error, estimate: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandLine.Failure(CliDiagnosticCodes.IoFailure, $"Couldn't measure story '{settings.Root}': {ex.Message}",
                json, writers.Output, writers.Error);
        }
        var success = result.Success && (!settings.WarningsAsErrors || !result.Warnings.Any());
        if (json)
        {
            CommandLine.WriteJson(new ValidationOutput(1, success,
                result.Diagnostics.Select(DiagnosticOutput.FromCompiler).ToArray()), writers.Output);
        }
        else
        {
            foreach (var diagnostic in result.Diagnostics)
            {
                CommandLine.WriteHumanDiagnostic(writers.Output, diagnostic.ToString());
            }
            writers.Output.WriteLine(success ? "Validation succeeded." : "Validation failed.");
        }

        return success ? 0 : 1;
    }
}

internal sealed class InvocationFailure(string message, TextWriter output, TextWriter error)
{
    public string Message { get; } = message;
    public TextWriter Output { get; } = output;
    public TextWriter Error { get; } = error;
    public bool Json { get; set; }
}

public sealed class InvocationFailureSettings : CliSettings
{
    [CommandArgument(0, "[arguments]")]
    public string[] Arguments { get; set; } = [];

    [CommandOption("--format <FORMAT>")]
    public string? Format { get; set; }
}

public sealed class InvocationFailureCommand : Command<InvocationFailureSettings>
{
    public override int Execute(CommandContext context, InvocationFailureSettings settings, CancellationToken cancellationToken)
    {
        var failure = (InvocationFailure)context.Data!;
        failure.Json = settings.Format == "json";
        return failure.Json
            ? CommandLine.Failure(CliDiagnosticCodes.InvalidCommandOrOptions, failure.Message, true, failure.Output, failure.Error)
            : 2;
    }
}

internal sealed record DiagnosticOutput(string Code, string Severity, string Message, string File, int Line, int Column,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EndLine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EndColumn = null)
{
    public static DiagnosticOutput FromCompiler(Diagnostic diagnostic) => new(
        diagnostic.Code, diagnostic.Severity.ToString().ToLowerInvariant(), diagnostic.Message,
        diagnostic.Location.File, diagnostic.Location.Line, diagnostic.Location.Column,
        diagnostic.EndLocation?.Line, diagnostic.EndLocation?.Column);
}
internal sealed record ErrorOutput(string Code, string Message);
internal sealed record ValidationOutput(int SchemaVersion, bool Success, DiagnosticOutput[] Diagnostics,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ErrorOutput? Error = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ValidationOutput))]
internal partial class CliJsonContext : JsonSerializerContext;

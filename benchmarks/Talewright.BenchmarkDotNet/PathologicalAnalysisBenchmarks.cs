using System.Text;
using BenchmarkDotNet.Attributes;
using Talewright.Authoring;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.BenchmarkDotNet;

[MemoryDiagnoser]
[JsonExporterAttribute.Full]
public class PathologicalAnalysisBenchmarks
{
    private StorySource _variableChain = null!;
    private StorySource _hubMatrix = null!;
    private StorySource _deepManifest = null!;

    [Params(128, 256, 512)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _variableChain = BuildVariableChain(Size);
        _hubMatrix = BuildHubMatrix(Size);
        _deepManifest = BuildDeepManifest(Size);
        Compile(_variableChain);
        Compile(_hubMatrix);
        StoryLintAnalyzer.Analyze(StoryAnalyzer.Analyze(_deepManifest));
    }

    [Benchmark]
    public StoryDefinition CompileReverseDeclaredVariableChain() => Compile(_variableChain);

    [Benchmark]
    public StoryDefinition CompileHubSceneMatrix() => Compile(_hubMatrix);

    [Benchmark]
    public StoryLintResult LintDeepManifest() =>
        StoryLintAnalyzer.Analyze(StoryAnalyzer.Analyze(_deepManifest));

    private static StorySource BuildVariableChain(int size)
    {
        var tale = new StringBuilder("=== start\n");
        for (var index = size - 1; index >= 0; index--)
            tale.Append("~ var:value-").Append(index).Append(" = ")
                .AppendLine(index == 0 ? "1" : $"var:value-{index - 1}");
        tale.AppendLine("-> END");
        return Source("chain", "start", tale.ToString());
    }

    private static StorySource BuildHubMatrix(int size)
    {
        var tale = new StringBuilder();
        var hubCount = Math.Max(1, size / 4);
        for (var index = 0; index < size; index++)
        {
            tale.Append("=== scene-").AppendLine(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            tale.AppendLine(index < hubCount ? "@hub shared" : "@tags shared");
            tale.AppendLine("-> END");
        }
        return Source("hub-matrix", "scene-0", tale.ToString());
    }

    private static StorySource BuildDeepManifest(int width)
    {
        var yaml = new StringBuilder("""
            game:
              id: deep-lint
              title: Deep lint
              start: start
            characters:
              player:
                first-name: Ada
            payload:
            """).AppendLine();
        const int depth = 60;
        for (var index = 0; index < depth; index++)
        {
            yaml.Append(' ', (index + 1) * 2)
                .Append("node-")
                .Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AppendLine(":");
        }
        for (var index = 0; index < width; index++)
        {
            yaml.Append(' ', (depth + 1) * 2)
                .Append("value-")
                .Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AppendLine(": sample");
        }

        return new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml.ToString(),
            ["main.tale"] = "=== start\n-> END",
        });
    }

    private static StorySource Source(string id, string start, string tale) => new(
        new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = $"""
                game:
                  id: {id}
                  title: Pathological analysis
                  start: {start}
                characters:
                  player:
                    first-name: Ada
                """,
            ["main.tale"] = tale,
        });

    private static StoryDefinition Compile(StorySource source) =>
        StoryCompiler.Compile(source).Story
        ?? throw new InvalidOperationException("The generated pathological story did not compile.");
}

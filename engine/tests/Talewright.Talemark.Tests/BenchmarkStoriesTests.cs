using System.Security.Cryptography;
using System.Text;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Talemark.Tests;

public sealed class BenchmarkStoriesTests
{
    [Theory]
    [InlineData(100, 11_883, "01E70260A966976812789CEE03AB42AC872919D547A11518D17126AB46F8B1F2")]
    [InlineData(1_000, 120_783, "BC78FD4DCBC2E8A88CDC64C063A25CE03455A8745CC8BB64EB4161B1245E068A")]
    [InlineData(10_000, 1_236_783, "6F9A7F38050BD5CD2E42006069E5BDE8972F2719460B383F1F9050F08B3B5BD5")]
    public void Reference_scene_loops_preserve_their_source_bytes(int scenes, int expectedBytes, string expectedHash)
    {
        var source = BenchmarkStories.CreateSceneLoop(scenes);

        Assert.Equal("""
            game:
              id: benchmark
              title: Benchmark
              start: scene.0
              seed: 42
            characters:
              player:
                first-name: Tester
            """, source.Files[StorySource.ManifestFileName]);
        Assert.Equal(expectedBytes, PerformanceSource.Utf8ByteCount(source));
        var tale = source.Files[BenchmarkStories.TaleFileName];
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tale))));
    }

    [Fact]
    public void Scene_loop_compiles_with_one_choice_per_scene()
    {
        var result = StoryCompiler.Compile(BenchmarkStories.CreateSceneLoop(5));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Equal(5, result.Story!.Scenes.Count);
        Assert.All(result.Story.Scenes, scene => Assert.Single(scene.Choices));
    }

    [Fact]
    public void Scene_loop_requires_a_positive_scene_count()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchmarkStories.CreateSceneLoop(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchmarkStories.CreateSceneLoop(-1));
    }

    [Fact]
    public void Benchmark_report_includes_measurements_and_budget_status()
    {
        var report = BenchmarkReport.Measurement("Compile", 2.55, 3.73, 1_496_496, 1_496_496,
            11_883, 125.94, 125.94, 500, 130);

        Assert.Contains("[PASS] Compile", report);
        Assert.Contains("2.55 /      3.73 ms", report);
        Assert.Contains("1,496,496 / 1,496,496 B", report);
        Assert.Contains("Source: 11,883 B", report);
        Assert.Contains("125.94 / 125.94 (limit 130.00 B/B)", report);
        Assert.Contains("p95 limit: 500 ms", report);
        Assert.DoesNotContain('\t', report);
    }

    [Fact]
    public void Benchmark_report_distinguishes_report_only_and_exceeded_limits()
    {
        Assert.Contains("[INFO]", BenchmarkReport.Measurement("Analysis", 1, 2, 100, 200, null, null, null, null, null));
        Assert.Contains("[FAIL]", BenchmarkReport.Measurement("Time", 1, 501, 100, 200, null, null, null, 500, null));
        Assert.Contains("[FAIL]", BenchmarkReport.Measurement("Allocation", 1, 2, 100, 200, 10, 10, 20, null, 19));
        Assert.Contains("[FAIL]", BenchmarkReport.CompletionQuery("Query", 2_000, 1, 2, 3_000, 3_501, 42, 3_500));
        Assert.Contains("[PASS]", BenchmarkReport.CompletionQuery("Query", 2_000, 1, 2, 3_000, 3_500, 42, 3_500));
    }

    [Fact]
    public void Benchmark_report_summarizes_all_budget_failures()
    {
        Assert.Contains("Result: PASS", BenchmarkReport.Summary([], 1.5));
        var report = BenchmarkReport.Summary(["Compile exceeded its budget", "Query exceeded its budget"], 19.48);
        Assert.Contains("Result: FAIL", report);
        Assert.Contains("19.48 s", report);
        Assert.Contains("  - Compile exceeded its budget", report);
        Assert.Contains("  - Query exceeded its budget", report);
    }
}

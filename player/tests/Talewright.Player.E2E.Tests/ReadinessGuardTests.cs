using System.Text.RegularExpressions;

namespace Talewright.Player.E2E.Tests;

/// <summary>
/// Tests act and observe through the drivers, which wait for the player's readiness contract. Raw keyboard input,
/// pinned element handles, fixed sleeps and timeout overrides bypass that gate, so each remaining use is listed with
/// its reason. The counts are exact: a new use must be justified here, and a removed use must shrink its allowance.
/// </summary>
[Trait("Host", "Browser")]
public sealed class ReadinessGuardTests
{
    private const string Poll = "Bounded poll interval inside a condition loop with its own deadline.";
    private const string NotPlayer = "Exercises C# services directly; no player page is involved.";

    private static readonly string[] Drivers = ["PlayerDriver.cs", "NativePlayerDriver.cs", "ReadinessGuardTests.cs"];

    private static readonly Dictionary<string, (string Pattern, string Example)> Bypasses = new(StringComparer.Ordinal)
    {
        ["keyboard"] = (@"\bKeyboard\.", "Use Driver.PressAsync."),
        ["element-handle"] = (@"\bElementHandleAsync\(", "Use WaitForElement or locator.EvaluateAsync."),
        ["wait-for-timeout"] = (@"\bWaitForTimeoutAsync\(", "Wait for the expected state instead."),
        ["default-timeout"] = (@"\bSetDefaultTimeout\(", "Keep the shared timeouts from PlayerTest."),
        ["task-delay"] = (@"\bTask\.Delay\(", "Wait for the expected state instead."),
    };

    private static readonly Dictionary<(string File, string Bypass), (int Count, string Reason)> Allowed = new()
    {
        [("SavePortabilityTests.cs", "element-handle")] = (1, "Pins the old file input to prove the import replaced it."),
        [("StoryUpdateTests.cs", "element-handle")] = (1, "Pins the old file input to prove the import replaced it."),

        [("ImageRenderingTests.cs", "wait-for-timeout")] = (1, "Absence check: no image request before the image is scrolled into view."),
        [("PresentationTests.cs", "wait-for-timeout")] = (1, "Absence check: pressing an unavailable choice's number does not advance."),

        [("PlayerTest.cs", "default-timeout")] = (2, "Sets the shared default for every browser context."),
        [("BrowserObservationTests.cs", "default-timeout")] = (1, "Driver self-test: hidden busy regions must not make observation wait."),
        [("HistoryNavigationPerformanceTests.cs", "default-timeout")] = (2, "Large-corpus performance test needs longer operations."),
        [("RealCorpusPerformanceTests.cs", "default-timeout")] = (4, "Large-corpus performance test needs longer operations."),

        [("BrowserObservationTests.cs", "task-delay")] = (1, "Absence check: the reload must not finish while startup is held."),
        [("ImageRenderingTests.cs", "task-delay")] = (2, "A reading interval before measuring warm navigation, and a bounded poll."),
        [("NativeHostTests.cs", "task-delay")] = (1, "Absence check: pressing an unavailable choice's number does not advance."),
        [("NativeImageTests.cs", "task-delay")] = (2, "A reading interval before measuring image warming, and a bounded poll."),
        [("SaveHistoryTests.cs", "task-delay")] = (2, "Separates save timestamps for newest-first sorting, and a bounded poll."),
        [("PlayerTest.cs", "task-delay")] = (4, Poll),
        [("DebuggerTests.cs", "task-delay")] = (6, Poll),
        [("DiagnosticReportNativeTests.cs", "task-delay")] = (2, Poll),
        [("LostRelicDreamTests.cs", "task-delay")] = (2, Poll),
        [("NativeCliDiagnosticReportTests.cs", "task-delay")] = (2, Poll),
        [("NativeCliRunTests.cs", "task-delay")] = (1, Poll),
        [("NativeStoryScriptTests.cs", "task-delay")] = (1, Poll),
        [("NativeStoryThemeTests.cs", "task-delay")] = (1, Poll),
        [("PlayerBehaviorTests.cs", "task-delay")] = (2, Poll),
        [("PublishedImageFailureTests.cs", "task-delay")] = (2, Poll),
        [("PublishedImageTests.cs", "task-delay")] = (1, Poll),
        [("QuickSaveTests.cs", "task-delay")] = (2, Poll),
        [("SavePortabilityTests.cs", "task-delay")] = (3, Poll),
        [("StandaloneArtifactTests.cs", "task-delay")] = (2, Poll),
        [("StandaloneDiagnosticsTests.cs", "task-delay")] = (3, Poll),
        [("StoryUpdateTests.cs", "task-delay")] = (1, Poll),
        [("ToolbarTests.cs", "task-delay")] = (1, Poll),
        [("ImageLeaseTests.cs", "task-delay")] = (3, NotPlayer),
        [("PlayerApiStartupTests.cs", "task-delay")] = (1, NotPlayer),
        [("PublishedStoryLibraryTests.cs", "task-delay")] = (1, NotPlayer),
        [("StoryImageWarmerTests.cs", "task-delay")] = (2, NotPlayer),
    };

    [Fact]
    public void Tests_do_not_bypass_the_driver_readiness_gate()
    {
        var directory = Path.Combine(RepositoryRoot(), "player", "tests", "Talewright.Player.E2E.Tests");
        var found = new Dictionary<(string File, string Bypass), int>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal)
                || Drivers.Contains(relative, StringComparer.Ordinal))
            {
                continue;
            }

            var source = File.ReadAllText(path);
            foreach (var (name, bypass) in Bypasses)
            {
                var count = Regex.Count(source, bypass.Pattern);
                if (count != 0)
                {
                    found[(relative, name)] = count;
                }
            }
        }

        var failures = found
            .Where(use => !Allowed.TryGetValue(use.Key, out var allowed) || allowed.Count < use.Value)
            .Select(use => $"{use.Key.File}: {use.Value} {use.Key.Bypass} use(s) bypass the driver readiness gate. "
                + Bypasses[use.Key.Bypass].Example)
            .Concat(Allowed
                .Where(allowed => found.GetValueOrDefault(allowed.Key) < allowed.Value.Count)
                .Select(allowed => $"{allowed.Key.File}: allows {allowed.Value.Count} {allowed.Key.Bypass} use(s) "
                    + $"but has {found.GetValueOrDefault(allowed.Key)}; shrink the allowance."))
            .ToArray();
        Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));
    }

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx")))
        {
            root = root.Parent;
        }

        return root?.FullName ?? throw new DirectoryNotFoundException("Could not find the repository root.");
    }
}

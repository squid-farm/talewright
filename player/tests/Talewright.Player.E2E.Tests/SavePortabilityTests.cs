using System.Diagnostics;
using Microsoft.Playwright;
using Talewright.Runtime;
using Talewright.Runtime.Saves;
using Talewright.Testing;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace Talewright.Player.E2E.Tests;

public sealed class SavePortabilityTests(WebHostFixture host, ITestOutputHelper output) : PlayerTest(host, output)
{
    private static StoryFixture Fixture() => TestStories.Linear with
    {
        Yaml = TestStories.DefaultManifest($"portable-{Guid.NewGuid():N}").Build(),
    };

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Downloaded_save_can_be_imported_without_changing_the_active_playthrough()
    {
        var fixture = Fixture();
        await Upload(fixture);
        await Driver.ClickAsync("Saves");
        await Page.GetByLabel("Save name", new() { Exact = true }).FillAsync("Before the door");
        await Driver.ClickAsync("Save game");
        await Expect(SaveStatus).ToContainTextAsync("Saved 'Before the door'.");

        var download = await Page.RunAndWaitForDownloadAsync(() => Driver.ClickAsync("Export Before the door"));
        Assert.Equal("Player Test - Before the door" + SaveFormat.FileExtension, download.SuggestedFilename);
        await using var stream = await download.CreateReadStreamAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var bytes = buffer.ToArray();
        Assert.Equal(await ReadStoredAsync(fixture.Compile().Id, "Before the door"), bytes);
        // A WASM-written save decodes and restores on the desktop runtime; compare decoded saves, not Deflate bytes.
        var story = fixture.Compile();
        var decoded = SaveFormat.Read(bytes);
        Assert.Equal((story.Id, story.Version, 0), (decoded.StoryId, decoded.StoryVersion, decoded.Cursor));
        Assert.Equal(StoryHistory.Restore(story, bytes).ProgressKey, StoryHistory.DescribeSave("Before the door", bytes).ProgressKey);

        await Driver.ClickAsync("Close saves");
        await Choose("Walk onward");
        await Observe(new(null, "Second passage text."));
        await Driver.ClickAsync("Saves");
        await Page.GetByLabel("Save name", new() { Exact = true }).FillAsync("Imported");
        await ImportAsync("backup" + SaveFormat.FileExtension, bytes);
        await Expect(SaveStatus).ToContainTextAsync("Imported 'Imported'.");
        await Driver.ClickAsync("Close saves");
        await Observe(new(null, "Second passage text."));

        await Driver.ClickAsync("Saves");
        await Driver.ClickAsync("Load Imported");
        await Driver.ClickAsync("Load save");
        await Observe(new(null, "First passage"));
    }

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Invalid_imports_and_cancelled_overwrites_preserve_the_slot_and_playthrough()
    {
        var fixture = Fixture();
        var story = fixture.Compile();
        var advanced = new StoryHistory(story, 7);
        advanced.Choose("c0");
        var valid = advanced.Save();
        await Upload(fixture);
        await Driver.ClickAsync("Saves");
        await Driver.ClickAsync("Save game");
        await Expect(SaveStatus).ToContainTextAsync("Saved 'My save'.");
        var original = await ReadStoredAsync(story.Id, "My save");

        var decoded = SaveFormat.Read(valid);
        var changedOutcomeIdentities = decoded.ReplayChoiceIdentities!.Select(identity => identity.ToArray()).ToArray();
        changedOutcomeIdentities[0][0] ^= 1;
        var invalid = new (byte[] Bytes, string Message)[]
        {
            ("broken"u8.ToArray(), "malformed"),
            (valid[..^1], "malformed"),
            ([.. valid[..4], 4, .. valid[5..]], "unsupported format"),
            ([.. valid[..4], 5, .. valid[5..]], "unsupported format"),
            ([.. valid[..4], 99, .. valid[5..]], "unsupported format"),
            ("""{"formatVersion":2,"storyId":"player-test"}"""u8.ToArray(), "unsupported format"),
            (SaveFormat.Write(decoded with { ContentFingerprint = "different", Continuation = null }), $"Version {story.Version} of {story.Title} has changed"),
            (SaveFormat.Write(decoded with { StoryId = "different" }), "different story"),
            (SaveFormat.Write(decoded with { StoryVersion = "different", Continuation = null }), $"Version different of {story.Title} has changed"),
            (SaveFormat.Write(decoded with { ReplayChoiceIdentities = changedOutcomeIdentities }), "cannot continue"),
        };
        foreach (var (bytes, message) in invalid)
        {
            await ImportAsync("invalid" + SaveFormat.FileExtension, bytes);
            await Expect(Page.GetByRole(AriaRole.Alert)).ToContainTextAsync(message);
            Assert.Equal(original, await ReadStoredAsync(story.Id, "My save"));
            await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Confirm import" })).ToHaveCountAsync(0);
        }

        // Playwright can't send a buffer this large, so the oversized save is a sparse file on disk.
        var oversized = Path.Combine(Path.GetTempPath(), $"oversized-{Guid.NewGuid():N}{SaveFormat.FileExtension}");
        try
        {
            using (var file = File.Create(oversized))
            {
                file.SetLength(StoryHistory.MaxSaveBytes + 1L);
            }

            await ImportAsync(oversized);
            await Expect(Page.GetByRole(AriaRole.Alert)).ToContainTextAsync(
                $"too large to import (maximum {StoryHistory.MaxSaveBytes / 1024 / 1024:N0} MiB)");
            Assert.Equal(original, await ReadStoredAsync(story.Id, "My save"));
            await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Confirm import" })).ToHaveCountAsync(0);
        }
        finally
        {
            File.Delete(oversized);
        }

        await ImportAsync("valid" + SaveFormat.FileExtension, valid);
        var confirmation = Page.GetByRole(AriaRole.Region, new() { Name = "Confirm import" });
        await Expect(confirmation).ToBeVisibleAsync();
        await Driver.ClickAsync("Keep existing save");
        Assert.Equal(original, await ReadStoredAsync(story.Id, "My save"));
        await ImportAsync("valid" + SaveFormat.FileExtension, valid);
        await Driver.ClickAsync("Replace with imported save");
        await Expect(SaveStatus).ToContainTextAsync("Imported 'My save'.");
        Assert.Equal(valid, await ReadStoredAsync(story.Id, "My save"));
        await Driver.ClickAsync("Close saves");
        await Observe(new(null, "First passage"));

        await Driver.ClickAsync("Saves");
        await Driver.ClickAsync("Load My save");
        await Driver.ClickAsync("Load save");
        await Observe(new(null, "Second passage text."));
    }

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Indexeddb_round_trips_a_save_far_larger_than_real_playthroughs()
    {
        // The configured maximum is a damaged-file guard; browser quota, not Talewright, bounds what IndexedDB
        // accepts near it. 64 MiB is six times the former cap and far above measured 100,000-choice saves.
        const int largeSaveBytes = 64 * 1024 * 1024;
        var fixture = Fixture();
        await Upload(fixture);
        var roundTrips = await Page.EvaluateAsync<bool>("""
            async ({ storyId, maxSaveBytes, largeSaveBytes }) => {
                const store = await import('./_content/Talewright.Player/Saves/IndexedDbSaveStore.js');
                store.configure(maxSaveBytes);
                const source = new Uint8Array(largeSaveBytes);
                for (let index = 0; index < source.length; index++) source[index] = index % 251;
                await store.write(storyId, "Large save", source, false);
                const saved = await store.read(storyId, "Large save");
                return saved.length === source.length
                    && source.every((value, index) => value === saved[index]);
            }
            """, new { storyId = fixture.Compile().Id, maxSaveBytes = StoryHistory.MaxSaveBytes, largeSaveBytes });
        Assert.True(roundTrips);
    }

    [Fact]
    [Trait("Host", "Linux")]
    public async Task Desktop_export_uses_the_suggested_name_and_writes_the_stored_bytes()
    {
        var fixture = Fixture();
        var story = fixture.Compile();
        var slot = $"Portable-{Guid.NewGuid():N}";
        // Test-only deviation: the native chooser is bypassed by the isolated test runner.
        var directory = Environment.GetEnvironmentVariable("TALEWRIGHT_TEST_ONLY_SAVE_EXPORT_DIRECTORY")
            ?? throw new InvalidOperationException("Run native tests through player/tests/run_e2e.py.");
        var path = Path.Combine(directory, $"Player Test - {slot}{SaveFormat.FileExtension}");
        await Upload(fixture);
        await Driver.ClickAsync("Saves");
        var native = Assert.IsType<NativePlayerDriver>(Driver);
        await native.FillAsync("Save name", slot);
        await Driver.ClickAsync("Save game");
        var timer = Stopwatch.StartNew();
        while (!(await native.SnapshotAsync()).Content.Contains($"Saved '{slot}'.", StringComparison.Ordinal))
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(15), "Saved game did not appear.");
            await Task.Delay(100);
        }

        await Driver.ClickAsync($"Export {slot}");
        timer.Restart();
        while (!File.Exists(path))
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(15), "Exported save file did not appear.");
            await Task.Delay(100);
        }
        Assert.Equal(await new FileSaveStore(NativeSaveRoot).ReadAsync(story.Id, slot),
            await File.ReadAllBytesAsync(path));
    }

    [Fact]
    [Trait("Host", "Linux")]
    public async Task Desktop_import_uses_the_native_file_chooser_and_preserves_play_until_load()
    {
        var fixture = Fixture();
        var story = fixture.Compile();
        var advanced = new StoryHistory(story, 7);
        advanced.Choose("c0");
        await Upload(fixture);
        await Observe(new(null, "First passage"));
        await Driver.ClickAsync("Saves");
        var native = Assert.IsType<NativePlayerDriver>(Driver);
        await native.FillAsync("Save name", "Imported");
        await native.UploadSaveAsync("backup" + SaveFormat.FileExtension, advanced.Save());
        var timer = Stopwatch.StartNew();
        while (!(await native.SnapshotAsync()).Content.Contains("Imported 'Imported'.", StringComparison.Ordinal))
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(15), "Imported save did not appear.");
            await Task.Delay(100);
        }
        await Driver.ClickAsync("Close saves");
        await Observe(new(null, "First passage"));
        await Driver.ClickAsync("Saves");
        await Driver.ClickAsync("Load Imported");
        await Driver.ClickAsync("Load save");
        await Observe(new(null, "Second passage text."));
    }

    private Task ImportAsync(string name, byte[] bytes) =>
        ImportAsync(input => input.SetInputFilesAsync(new FilePayload
        {
            Name = name,
            MimeType = "application/octet-stream",
            Buffer = bytes,
        }));

    private Task ImportAsync(string path) => ImportAsync(input => input.SetInputFilesAsync(path));

    private async Task ImportAsync(Func<ILocator, Task> setFiles)
    {
        await Page.GetByLabel("Save name", new() { Exact = true }).BlurAsync();
        var input = Page.GetByLabel("Import save file", new() { Exact = true });
        var previous = await input.ElementHandleAsync();
        await setFiles(input);
        await Page.WaitForFunctionAsync("element => !element.isConnected", previous);
    }

    private async Task<byte[]> ReadStoredAsync(string storyId, string slot) =>
        (await Page.EvaluateAsync<int[]>("""
            async ({ storyId, slot, maxSaveBytes }) => {
                const store = await import('./_content/Talewright.Player/Saves/IndexedDbSaveStore.js');
                store.configure(maxSaveBytes);
                return Array.from(await store.read(storyId, slot));
            }
            """, new { storyId, slot, maxSaveBytes = StoryHistory.MaxSaveBytes })).Select(Convert.ToByte).ToArray();
}

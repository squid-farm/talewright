using System.IO.Compression;
using Talewright.Player.Library;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class ArchiveImageTests
{
    [Theory]
    [InlineData("")]
    [InlineData("wrapped/")]
    public async Task Split_configuration_and_lazy_images_survive_archive_ownership(string prefix)
    {
        using var files = new ImageStoryFiles();
        var source = StorySource.FromDirectory(files.Root);
        var input = new MemoryStream();
        using (var output = new ZipArchive(input, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in source.Files.Keys.Concat(source.ImagePaths))
            {
                using var entry = output.CreateEntry(prefix + path).Open();
                using var file = File.OpenRead(Path.Combine(files.Root, path));
                file.CopyTo(entry);
            }
        }
        input.Position = 0;
        var loaded = ArchiveStoryImages.Open(input);
        Assert.True(StoryCompiler.Compile(loaded.Source).Success);
        Assert.Equal(source.Files.OrderBy(pair => pair.Key), loaded.Source.Files.OrderBy(pair => pair.Key));
        Assert.True(source.ImagePaths.SetEquals(loaded.Source.ImagePaths));
        Assert.NotNull(loaded.Images);
        await using (var actual = await loaded.Images.OpenAsync("images/photo.jpeg"))
        {
            using var copy = new MemoryStream();
            await actual.CopyToAsync(copy);
            Assert.Equal(File.ReadAllBytes(files.ImagePath), copy.ToArray());
        }
        Assert.True(input.CanRead);
        await loaded.DisposeAsync();
        Assert.False(input.CanRead);
        Assert.True(StoryCompiler.Compile(loaded.Source).Success);
    }

    [Fact]
    public async Task Images_above_former_combined_cap_allow_full_repeated_and_partial_reads()
    {
        using var input = ImageArchive(51 * 1024 * 1024);
        await using var loaded = ArchiveStoryImages.Open(input);
        Assert.NotNull(loaded.Images);
        await using (var partial = await loaded.Images.OpenAsync("images/large.png"))
            Assert.Equal(1, await partial.ReadAsync(new byte[1]));
        for (var i = 0; i < 2; ++i)
        {
            await using var stream = await loaded.Images.OpenAsync("images/large.png");
            await stream.CopyToAsync(Stream.Null);
            Assert.Equal(51 * 1024 * 1024, stream.Position);
        }
    }

    [Fact]
    public async Task Stylesheets_share_the_archive_asset_source_and_bounded_read_chunks()
    {
        const int stylesheetBytes = 100_000;
        using var input = new MemoryStream();
        using (var archive = new ZipArchive(input, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry(StorySource.ManifestFileName).Open()))
                writer.Write(TestStories.DefaultYaml + "\ntheme:\n  stylesheets:\n    - theme.css\n");
            using (var writer = new StreamWriter(archive.CreateEntry("main.tale").Open()))
                writer.Write("=== start\nArchive theme.\n-> END");
            using (var stylesheet = archive.CreateEntry("theme.css").Open())
            {
                var block = new byte[10_000];
                Array.Fill(block, (byte)'x');
                for (var remaining = stylesheetBytes; remaining > 0; remaining -= Math.Min(block.Length, remaining))
                    stylesheet.Write(block.AsSpan(0, Math.Min(block.Length, remaining)));
            }
        }

        input.Position = 0;
        await using var loaded = ArchiveStoryImages.Open(input);
        Assert.True(StoryCompiler.Compile(loaded.Source).Success);
        Assert.Contains("theme.css", loaded.Source.StylesheetPaths);
        await using var stream = await loaded.Images!.OpenAsync("theme.css");
        var chunk = new byte[stylesheetBytes];
        Assert.Equal(64 * 1024, await stream.ReadAsync(chunk));
        Assert.Equal(64 * 1024, stream.Position);
        Assert.Equal(stylesheetBytes - 64 * 1024, await stream.ReadAsync(chunk));
    }

    [Fact]
    public void Malformed_archive_releases_input()
    {
        var malformed = new MemoryStream([1, 2, 3]);
        Assert.Throws<InvalidDataException>(() => ArchiveStoryImages.Open(malformed));
        Assert.False(malformed.CanRead);
    }

    [Fact]
    public async Task Cancellation_and_teardown_close_retained_streams_without_reparsing()
    {
        var input = ImageArchive(1024);
        var loaded = ArchiveStoryImages.Open(input);
        Assert.NotNull(loaded.Images);
        using var cancellation = new CancellationTokenSource();
        await using var stream = await loaded.Images.OpenAsync("images/large.png", cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.ReadExactlyAsync(new byte[1]).AsTask());
        await loaded.DisposeAsync();
        Assert.False(input.CanRead);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await loaded.Images.OpenAsync("images/large.png"));
    }

    [Fact]
    public async Task Interleaved_readers_preserve_bytes_and_owner_teardown_closes_active_reads()
    {
        using var files = new ImageStoryFiles();
        var input = new MemoryStream(files.Zip());
        var loaded = ArchiveStoryImages.Open(input);
        Assert.NotNull(loaded.Images);
        await using var first = await loaded.Images.OpenAsync("images/photo.jpeg");
        await using var second = await loaded.Images.OpenAsync("images/pixel.png");
        var firstBytes = new MemoryStream();
        var secondBytes = new MemoryStream();
        using (firstBytes)
        using (secondBytes)
        {
            var firstBlock = new byte[17];
            var secondBlock = new byte[11];
            while (true)
            {
                var a = await first.ReadAsync(firstBlock);
                var b = await second.ReadAsync(secondBlock);
                firstBytes.Write(firstBlock, 0, a);
                secondBytes.Write(secondBlock, 0, b);
                if (a == 0 && b == 0) break;
            }
            Assert.Equal(File.ReadAllBytes(files.ImagePath), firstBytes.ToArray());
            Assert.Equal(File.ReadAllBytes(Path.Combine(files.Root, "images", "pixel.png")), secondBytes.ToArray());
        }
        await loaded.DisposeAsync();
        Assert.False(input.CanRead);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.ReadExactlyAsync(new byte[1]).AsTask());
        await loaded.DisposeAsync();
    }

    private static MemoryStream ImageArchive(int imageBytes)
    {
        var input = new MemoryStream();
        using (var output = new ZipArchive(input, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifest = new ManifestFaker("archive", "Archive", "start");
            manifest.Character("player", "Tester");
            using (var writer = new StreamWriter(output.CreateEntry(StorySource.ManifestFileName).Open()))
                writer.Write(manifest.Build());
            using (var writer = new StreamWriter(output.CreateEntry("main.tale").Open()))
                writer.Write(string.Join('\n', SceneFaker.Header("start"), "Archive text.", DivertFaker.To("END")));
            using var image = output.CreateEntry("images/large.png").Open();
            var block = new byte[64 * 1024];
            for (var remaining = imageBytes; remaining > 0; remaining -= Math.Min(block.Length, remaining))
                image.Write(block.AsSpan(0, Math.Min(block.Length, remaining)));
        }
        input.Position = 0;
        return input;
    }
}

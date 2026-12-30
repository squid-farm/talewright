using System.Buffers.Binary;
using Microsoft.JSInterop;
using Talewright.Player.Library;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.E2E.Tests;

public sealed class ImageLeaseTests
{
    private sealed class ImageSource(string root) : IStoryAssetSource
    {
        public int Opens { get; private set; }
        public bool Disposed { get; private set; }

        public ValueTask<Stream> OpenAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.False(Disposed);
            ++Opens;
            return ValueTask.FromResult<Stream>(File.OpenRead(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))));
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Browser : IJSRuntime, IJSObjectReference
    {
        private int _transfers;
        public int Transfers => Volatile.Read(ref _transfers);
        private int _requests;
        private int _imports;
        public List<string> Revoked { get; } = [];
        public TaskCompletionSource? Gate { get; set; }
        public TaskCompletionSource? BeforeRead { get; set; }
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fail { get; set; }
        public bool DisconnectOnRevoke { get; set; }
        public int FailedImports { get; set; }
        public int Imports => Volatile.Read(ref _imports);
        public int ModulesDisposed { get; private set; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, params object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);
        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken,
            params object?[]? args)
        {
            object? result = null;
            switch (identifier)
            {
                case "import":
                    if (Interlocked.Increment(ref _imports) <= FailedImports)
                        throw new JSException("Module import failed");
                    result = this;
                    break;
                case "createUrl":
                    var number = Interlocked.Increment(ref _requests);
                    var reference = Assert.IsType<DotNetStreamReference>(args![0]);
                    Reading.TrySetResult();
                    if (BeforeRead is not null) await BeforeRead.Task;
                    using (var bytes = new MemoryStream()) await reference.Stream.CopyToAsync(bytes, cancellationToken);
                    Interlocked.Increment(ref _transfers);
                    if (Gate is not null) await Gate.Task;
                    if (Fail) throw new JSException("Transfer failed");
                    result = "blob:test-" + number;
                    break;
                case "revokeUrl":
                    if (DisconnectOnRevoke) throw new JSDisconnectedException("The browser is disconnected.");
                    var url = Assert.IsType<string>(args![0]);
                    Assert.DoesNotContain(url, Revoked);
                    Revoked.Add(url);
                    break;
                default: throw new InvalidOperationException(identifier);
            }
            return result is TValue value ? value : default!;
        }
        public ValueTask DisposeAsync() { ++ModulesDisposed; return ValueTask.CompletedTask; }
    }

    [Fact]
    public async Task Final_lease_retirement_drains_an_in_flight_stream_before_revoking_its_url()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { BeforeRead = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var lease = owner.Acquire("images/photo.jpeg", browser);
        await browser.Reading.Task;
        var retiring = lease.DisposeAsync().AsTask();
        Assert.False(retiring.IsCompleted);
        browser.BeforeRead.SetResult();
        Assert.Equal("blob:test-1", await lease.Url);
        await retiring;
        Assert.Equal(1, browser.Transfers);
        Assert.Equal(["blob:test-1"], browser.Revoked);
    }

    [Fact]
    public async Task Final_lease_retirement_tolerates_a_disconnected_browser()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { DisconnectOnRevoke = true };
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var lease = owner.Acquire("images/photo.jpeg", browser);
        await lease.Url;

        await lease.DisposeAsync();
    }

    [Fact]
    public async Task Same_resolved_path_shares_transfer_until_final_lease_then_reads_live_file_again()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser();
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var first = owner.Acquire("images/photo.jpeg", browser);
        var second = owner.Acquire("images/photo.jpeg", browser);
        Assert.Same(first.Url, second.Url);
        Assert.Equal(await first.Url, await second.Url);
        Assert.Equal(1, browser.Transfers);
        await first.DisposeAsync();
        Assert.Empty(browser.Revoked);
        File.Delete(files.ImagePath);
        Assert.Equal("blob:test-1", await second.Url);
        await second.DisposeAsync();
        Assert.Equal(["blob:test-1"], browser.Revoked);
        var retry = owner.Acquire("images/photo.jpeg", browser);
        await Assert.ThrowsAsync<FileNotFoundException>(() => retry.Url);
        await retry.DisposeAsync();
    }

    [Fact]
    public async Task New_generation_does_not_reuse_a_prior_active_transfer()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser();
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var previous = owner.Acquire("images/photo.jpeg", browser);
        Assert.Equal("blob:test-1", await previous.Url);

        owner.BeginGeneration();
        Assert.Null(owner.TryAcquireExisting("images/photo.jpeg"));
        Assert.Equal("blob:test-1", await previous.Url);

        File.Delete(files.ImagePath);
        var current = owner.Acquire("images/photo.jpeg", browser);
        await Assert.ThrowsAsync<FileNotFoundException>(() => current.Url);
        await previous.DisposeAsync();
        await current.DisposeAsync();

        Assert.Equal(["blob:test-1"], browser.Revoked);
    }

    [Fact]
    public async Task Initiator_unmount_does_not_cancel_transfer_needed_by_another_holder()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { Gate = new() };
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var first = owner.Acquire("images/photo.jpeg", browser);
        var second = owner.Acquire("images/photo.jpeg", browser);
        await first.DisposeAsync();
        Assert.False(second.Url.IsCompleted);
        browser.Gate.SetResult();
        Assert.Equal("blob:test-1", await second.Url);
        await second.DisposeAsync();
        Assert.Single(browser.Revoked);
    }

    [Fact]
    public async Task Late_retired_transfer_cannot_touch_new_entry_for_the_same_path()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { Gate = new() };
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var old = owner.Acquire("images/photo.jpeg", browser);
        while (browser.Transfers == 0) await Task.Delay(1);
        var retiring = old.DisposeAsync().AsTask();
        var replacement = owner.Acquire("images/photo.jpeg", browser);
        browser.Gate.SetResult();
        await retiring;
        Assert.Equal("blob:test-2", await replacement.Url);
        Assert.Equal(["blob:test-1"], browser.Revoked);
        var additional = owner.Acquire("images/photo.jpeg", browser);
        Assert.Same(replacement.Url, additional.Url);
        await replacement.DisposeAsync();
        await additional.DisposeAsync();
        Assert.Equal(["blob:test-1", "blob:test-2"], browser.Revoked);
    }

    [Fact]
    public async Task Different_paths_and_generations_do_not_share_and_owner_teardown_drains_urls()
    {
        using var files = new ImageStoryFiles();
        var source = StorySource.FromDirectory(files.Root);
        var browser = new Browser();
        var first = StoryAssets.FromDirectory(source, files.Root);
        var second = StoryAssets.FromDirectory(source, files.Root);
        var a = first.Acquire("images/photo.jpeg", browser);
        var b = first.Acquire("images/pixel.png", browser);
        var c = second.Acquire("images/photo.jpeg", browser);
        await Task.WhenAll(a.Url, b.Url, c.Url);
        Assert.Equal(3, browser.Transfers);
        await first.DisposeAsync();
        Assert.Equal(2, browser.Revoked.Count);
        Assert.DoesNotContain(await c.Url, browser.Revoked);
        await a.DisposeAsync();
        await b.DisposeAsync();
        Assert.Equal(2, browser.Revoked.Count);
        await second.DisposeAsync();
        await c.DisposeAsync();
        Assert.Equal(3, browser.Revoked.Count);
        Assert.Equal(2, browser.ModulesDisposed);
    }

    [Fact]
    public async Task Owner_disposal_waits_for_late_browser_transfer_and_revokes_exactly_once()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { Gate = new() };
        var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var lease = owner.Acquire("images/photo.jpeg", browser);
        while (browser.Transfers == 0) await Task.Delay(1);
        var disposing = owner.DisposeAsync().AsTask();
        Assert.False(disposing.IsCompleted);
        browser.Gate.SetResult();
        await disposing;
        Assert.Equal(["blob:test-1"], browser.Revoked);
        await lease.DisposeAsync();
        Assert.Single(browser.Revoked);
    }

    [Fact]
    public async Task Failed_transfer_is_retired_and_reacquisition_can_retry()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { Fail = true };
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);
        var first = owner.Acquire("images/photo.jpeg", browser);
        await Assert.ThrowsAsync<JSException>(() => first.Url);
        await first.DisposeAsync();
        browser.Fail = false;
        var retry = owner.Acquire("images/photo.jpeg", browser);
        Assert.Equal("blob:test-2", await retry.Url);
        await retry.DisposeAsync();
        Assert.Equal(["blob:test-2"], browser.Revoked);
    }

    [Fact]
    public async Task Corrupt_archive_image_is_retired_without_breaking_other_images_or_the_story()
    {
        using var files = new ImageStoryFiles();
        files.EnlargeIllustrationAboveFormerArchiveLimit();
        var archive = files.Zip();
        using var input = new MemoryStream(archive, 0, archive.Length, writable: true, publiclyVisible: true);
        UnderstateImageLength(input);
        await using var loaded = ArchiveStoryImages.Open(input);
        Assert.NotNull(loaded.Images);
        var browser = new Browser();
        var corrupt = loaded.Images.Acquire("images/photo.jpeg", browser);
        await Assert.ThrowsAsync<InvalidDataException>(() => corrupt.Url);
        await corrupt.DisposeAsync();
        Assert.Equal(0, browser.Transfers);

        var valid = loaded.Images.Acquire("images/pixel.png", browser);
        Assert.Equal("blob:test-2", await valid.Url);
        await valid.DisposeAsync();
        Assert.Equal(1, browser.Transfers);
        Assert.Equal(["blob:test-2"], browser.Revoked);
        Assert.True(StoryCompiler.Compile(loaded.Source).Success);
    }

    [Fact]
    public async Task Failed_module_import_is_retried_for_a_later_image_acquisition()
    {
        using var files = new ImageStoryFiles();
        var browser = new Browser { FailedImports = 1 };
        await using var owner = StoryAssets.FromDirectory(StorySource.FromDirectory(files.Root), files.Root);

        var first = owner.Acquire("images/photo.jpeg", browser);
        await Assert.ThrowsAsync<JSException>(() => first.Url);
        await first.DisposeAsync();

        var retry = owner.Acquire("images/pixel.png", browser);
        Assert.Equal("blob:test-1", await retry.Url);
        await retry.DisposeAsync();

        Assert.Equal(2, browser.Imports);
    }

    [Fact]
    public async Task Backing_source_is_lazy_and_owned_until_async_transfer_cleanup_completes()
    {
        using var files = new ImageStoryFiles();
        var source = new ImageSource(files.Root);
        var browser = new Browser { Gate = new() };
        var owner = StoryAssets.FromSource(StorySource.FromDirectory(files.Root), source);
        Assert.Equal(0, source.Opens);

        var lease = owner.Acquire("images/photo.jpeg", browser);
        while (browser.Transfers == 0) await Task.Delay(1);
        var disposing = owner.DisposeAsync().AsTask();
        Assert.False(source.Disposed);
        browser.Gate.SetResult();
        await disposing;

        Assert.True(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Single(browser.Revoked);
        await lease.DisposeAsync();
    }

    private static void UnderstateImageLength(MemoryStream input)
    {
        var bytes = input.GetBuffer().AsSpan(0, checked((int)input.Length));
        for (var i = 0; i <= bytes.Length - 46; ++i)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[i..]) != 0x02014b50) continue;
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i + 28)..]);
            var name = System.Text.Encoding.UTF8.GetString(bytes.Slice(i + 46, nameLength));
            if (name == "images/photo.jpeg")
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes[(i + 24)..], 1);
                return;
            }
        }
        throw new InvalidOperationException("Missing test image central directory.");
    }
}

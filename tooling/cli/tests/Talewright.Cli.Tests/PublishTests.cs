using System.IO.Compression;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Cli.Tests;

[CollectionDefinition("Publish tests", DisableParallelization = true)]
public sealed class PublishTestsCollection
{
}

[Collection("Publish tests")]
public sealed class PublishTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"talewright-publish-test-{Guid.NewGuid():N}");
    private readonly HttpClient _templateHttpClient = new();
    private string Story => Path.Combine(_root, "story");
    private string Zip => Path.Combine(_root, "output.zip");
    private string SplitDirectory => Path.Combine(_root, "split");
    private string TemplateAssets => Path.Combine(_root, "template-assets");
    private PublishCommand.Operations TemplatePublication { get; }
    private string AllDirectory => Path.Combine(_root, "all-output");

    public PublishTests()
    {
        Directory.CreateDirectory(Path.Combine(Story, "chapters"));
        var manifest = new ManifestFaker("publish", "Publish", "a") { Talemark = 2 };
        manifest.Character("player", "Tester");
        File.WriteAllText(Path.Combine(Story, "story.talewright.yaml"), manifest.Build(trailingNewline: true));
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"), string.Join('\n',
            SceneFaker.Header("a"), "Hello.", DivertFaker.To("END")));
        File.WriteAllText(Path.Combine(Story, "private-notes.txt"), "Not story content");
        CreateTemplateAssets(PublishTemplateCache.CurrentCliVersion(), TemplateAssets);
        TemplatePublication = PublishCommand.Operations.Create(new PublishTemplateCache(
            Path.Combine(_root, "template-cache"),
            new Uri("https://example.invalid/releases/download/"),
            _templateHttpClient,
            TemplateAssets));
    }

    private (int Code, string Output, string Error) Run(params string[] args)
        => RunControlled(new UnreadableInput(), inputRedirected: true, args: args);

    private (int Code, string Output, string Error) RunControlled(TextReader input,
        bool inputRedirected = false, bool outputRedirected = false, bool errorRedirected = false,
        PublishCommand.Operations? publication = null, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(["publish", Story, "--output", Zip, .. args], output, error,
            new CliInput(input, inputRedirected, outputRedirected, errorRedirected), publication ?? TemplatePublication);
        return (code, output.ToString(), error.ToString());
    }

    private (int Code, string Output, string Error) RunWithoutDotnet(params string[] args)
    {
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        var unavailablePath = Path.Combine(_root, "empty-path");
        Directory.CreateDirectory(unavailablePath);
        try
        {
            Environment.SetEnvironmentVariable("PATH", unavailablePath);
            return RunControlled(new UnreadableInput(), inputRedirected: true, args: args);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
        }
    }

    private sealed class UnreadableInput : TextReader
    {
        public override string? ReadLine() => throw new InvalidOperationException("Input must not be read.");
    }

    private PublishCommand.Operations DuringArchive(Action action) => TemplatePublication with
    {
        CreateZip = (content, path) =>
        {
            TemplatePublication.CreateZip(content, path);
            action();
        },
    };

    private static void CreateTemplateAssets(string version, string directory)
    {
        Directory.CreateDirectory(directory);
        AddTemplate("web", null);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            AddTemplate("desktop", runtime);
        }

        void AddTemplate(string target, string? runtime)
        {
            var name = $"talewright-publish-template-{target}{(runtime is null ? "" : "-" + runtime)}-{version}.zip";
            var archivePath = Path.Combine(directory, name);
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                AddEntry(archive, ".talewright-template.json",
                    JsonSerializer.Serialize(new { version, target, runtime }), 0x1A4);
                if (target == "web")
                {
                    AddEntry(archive, "index.html", "<html>prebuilt web template</html>", 0x1A4);
                    AddEntry(archive, "runtime.wasm", "prebuilt web runtime", 0x1A4);
                }
                else
                {
                    var executable = runtime!.StartsWith("win-", StringComparison.Ordinal)
                        ? "Talewright.Host.Desktop.exe"
                        : "Talewright.Host.Desktop";
                    AddEntry(archive, executable, runtime, 0x1ED);
                    AddEntry(archive, "runtime.json", "prebuilt desktop runtime", 0x1A4);
                }
            }

            var checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivePath))).ToLowerInvariant();
            File.WriteAllText(archivePath + ".sha256", $"{checksum}  {name}\n");
        }

        static void AddEntry(ZipArchive archive, string name, string content, int mode)
        {
            var entry = archive.CreateEntry(name);
            entry.ExternalAttributes = ((mode | 0x8000) << 16);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }

    [Fact]
    public void Development_templates_are_resolved_locally_and_checked_before_caching()
    {
        const string version = "0.0.0-dev.localtest";
        var cacheRoot = Path.Combine(_root, "development-cache");
        var assets = Path.Combine(cacheRoot, "development-assets", version);
        CreateTemplateAssets(version, assets);
        var cache = new PublishTemplateCache(cacheRoot, new Uri("https://example.invalid/"), _templateHttpClient);
        var web = cache.GetTemplate(version, "web", null);
        Assert.True(File.Exists(Path.Combine(web, "index.html")));
        File.Delete(Path.Combine(assets, $"talewright-publish-template-web-{version}.zip"));
        Assert.Equal(web, cache.GetTemplate(version, "web", null));
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            var executable = runtime.StartsWith("win-", StringComparison.Ordinal)
                ? "Talewright.Host.Desktop.exe" : "Talewright.Host.Desktop";
            Assert.True(File.Exists(Path.Combine(cache.GetTemplate(version, "desktop", runtime), executable)));
        }

        const string badVersion = "0.0.0-dev.badchecksum";
        var badAssets = Path.Combine(cacheRoot, "development-assets", badVersion);
        CreateTemplateAssets(badVersion, badAssets);
        File.WriteAllText(Path.Combine(badAssets, $"talewright-publish-template-web-{badVersion}.zip.sha256"),
            new string('0', 64));
        Assert.Throws<InvalidDataException>(() => cache.GetTemplate(badVersion, "web", null));
        File.Delete(Path.Combine(badAssets, $"talewright-publish-template-web-{badVersion}.zip.sha256"));
        Assert.Throws<FileNotFoundException>(() => cache.GetTemplate(badVersion, "web", null));
    }

    [Fact]
    public void Omitted_talemark_version_does_not_fail_publication()
    {
        var manifestPath = Path.Combine(Story, "story.talewright.yaml");
        File.WriteAllText(manifestPath,
            File.ReadAllText(manifestPath).Replace("  talemark: 2\n", "", StringComparison.Ordinal));

        var result = Run("-a", "--target", "web");

        Assert.True(result.Code == 0, result.Error + result.Output);
    }

    [Fact]
    public void Standalone_publication_packages_prebuilt_templates_without_the_dotnet_sdk()
    {
        var web = RunWithoutDotnet("-a", "--target", "web");
        Assert.True(web.Code == 0, web.Error + web.Output);
        using (var archive = ZipFile.OpenRead(Zip))
        {
            Assert.Equal("<html>prebuilt web template</html>", ReadEntry(archive, "index.html"));
            Assert.Equal("prebuilt web runtime", ReadEntry(archive, "runtime.wasm"));
            Assert.NotNull(archive.GetEntry("story/story.talewright.yaml"));
        }

        File.Delete(Path.Combine(TemplateAssets,
            $"talewright-publish-template-web-{PublishTemplateCache.CurrentCliVersion()}.zip"));
        var webCacheHit = RunWithoutDotnet("-a", "--target", "web", "--force");
        Assert.True(webCacheHit.Code == 0, webCacheHit.Error + webCacheHit.Output);

        var desktop = RunWithoutDotnet("-a", "--target", "desktop", "--runtime", "linux-x64", "--force");
        Assert.True(desktop.Code == 0, desktop.Error + desktop.Output);
        using var desktopArchive = ZipFile.OpenRead(Zip);
        AssertDesktopRoot(desktopArchive, "Publish");
        Assert.Equal("linux-x64", ReadEntry(desktopArchive, "Publish/internal/linux-x64/Talewright.Host.Desktop"));
        Assert.Equal("prebuilt desktop runtime", ReadEntry(desktopArchive, "Publish/internal/linux-x64/runtime.json"));
        Assert.NotNull(desktopArchive.GetEntry("Publish/Publish.sh"));
    }

    [Fact]
    public void Split_and_all_archive_names_use_the_declared_story_version()
    {
        var manifest = new ManifestFaker("publish", "Publish", "a") { Version = "1.2.3 / candidate" };
        manifest.Character("player", "Tester");
        File.WriteAllText(Path.Combine(Story, "story.talewright.yaml"), manifest.Build(trailingNewline: true));

        var split = RunSplitControlled(new UnreadableInput(), inputRedirected: true, publication: SplitBuilds());
        Assert.Equal(0, split.Code);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            Assert.True(File.Exists(Path.Combine(SplitDirectory, $"publish-v1.2.3-candidate-{runtime}.zip")));
        }

        var all = RunAllControlled(new UnreadableInput(), inputRedirected: true, publication: AllBuilds());
        Assert.Equal(0, all.Code);
        Assert.True(File.Exists(Path.Combine(AllDirectory, "web", "publish-v1.2.3-candidate-web.zip")));
        Assert.True(File.Exists(Path.Combine(AllDirectory, "desktop", "publish-v1.2.3-candidate-desktop.zip")));
    }

    private static string ReadEntry(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData("1.2.3", "publish-v1.2.3-linux-x64.zip")]
    [InlineData(" release / candidate ", "publish-vrelease-candidate-linux-x64.zip")]
    [InlineData("", "publish-linux-x64.zip")]
    [InlineData(null, "publish-linux-x64.zip")]
    public void Archive_names_include_safe_declared_versions(string? version, string expected)
    {
        Assert.Equal(expected, PublishCommand.ArchiveName("publish", version, "linux-x64"));
    }

    private static void AssertDesktopRoot(ZipArchive archive, string folder)
    {
        Assert.NotEmpty(archive.Entries);
        Assert.All(archive.Entries, entry => Assert.StartsWith(folder + "/", entry.FullName));
    }

    private (int Code, string Output, string Error) RunSplitControlled(TextReader input,
        bool inputRedirected = false, PublishCommand.Operations? publication = null, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(
            ["publish", Story, "--output", SplitDirectory, "-a", "--target", "desktop", "--split", .. args],
            output, error, new CliInput(input, inputRedirected, false), publication ?? TemplatePublication);
        return (code, output.ToString(), error.ToString());
    }

    private (int Code, string Output, string Error) RunAllControlled(TextReader input,
        bool inputRedirected = false, PublishCommand.Operations? publication = null, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(
            ["publish", Story, "--output", AllDirectory, "-a", "--target", "all", .. args],
            output, error, new CliInput(input, inputRedirected, false), publication);
        return (code, output.ToString(), error.ToString());
    }

    private PublishCommand.Operations SplitBuilds(Action<string, string>? afterBuild = null) =>
        PublishCommand.Operations.Default with
        {
            BuildHost = (working, _, runtime, _, _, _) =>
            {
                var output = Path.Combine(working, "output");
                Directory.CreateDirectory(output);
                var executable = runtime!.StartsWith("win-", StringComparison.Ordinal)
                    ? "Talewright.Host.Desktop.exe" : "Talewright.Host.Desktop";
                File.WriteAllText(Path.Combine(output, executable), runtime);
                File.WriteAllText(Path.Combine(output, "Talewright.Host.Desktop.pdb"), runtime);
                afterBuild?.Invoke(runtime, output);
                return output;
            },
        };

    private void AssertSplitSet(string directory)
    {
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            var path = Path.Combine(directory, $"publish-{runtime}.zip");
            Assert.True(File.Exists(path), $"Missing archive for {runtime}.");
            using var archive = ZipFile.OpenRead(path);
            AssertDesktopRoot(archive, "Publish");
            var names = archive.Entries.Select(entry => entry.FullName["Publish/".Length..]).ToArray();
            Assert.Contains($"internal/{runtime}/Talewright.Host.Desktop.pdb", names);
            Assert.Contains("DEPLOYMENT.txt", names);
            Assert.Contains("ENGINE-LICENSE.txt", names);
            Assert.DoesNotContain(names, name => name.StartsWith("start.", StringComparison.Ordinal));
            Assert.DoesNotContain(names, name => PublishCommand.DesktopRuntimes.Any(other =>
                other != runtime && name.Contains(other, StringComparison.Ordinal)));
            using var deployment = new StreamReader(archive.GetEntry("Publish/DEPLOYMENT.txt")!.Open());
            Assert.Contains(runtime, deployment.ReadToEnd());
            var executable = runtime.StartsWith("win-", StringComparison.Ordinal)
                ? "Publish.cmd"
                : runtime.StartsWith("osx-", StringComparison.Ordinal)
                    ? "Publish.command"
                    : "Publish.sh";
            Assert.Contains(executable, names);
            using var reader = new StreamReader(archive.GetEntry($"Publish/internal/{runtime}/Talewright.Host.Desktop" +
                (runtime.StartsWith("win-", StringComparison.Ordinal) ? ".exe" : ""))!.Open());
            Assert.Equal(runtime, reader.ReadToEnd());
        }
    }

    [Fact]
    public void Final_web_payload_warning_counts_runtime_and_compressed_files_without_blocking_publication()
    {
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (working, _, _, _, _, _) =>
            {
                var output = Path.Combine(working, "output");
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "index.html"), "<html></html>");
                for (var i = 0; i < 500; ++i)
                {
                    File.WriteAllText(Path.Combine(output, $"runtime-{i}.wasm"), "runtime");
                    File.WriteAllText(Path.Combine(output, $"runtime-{i}.wasm.br"), "compressed");
                }
                return output;
            },
        };
        var result = RunControlled(new UnreadableInput(), inputRedirected: true,
            publication: publication, args: ["-a", "--target", "web"]);
        Assert.Equal(0, result.Code);
        Assert.Contains("final extracted web payload", result.Error);
        Assert.Contains("1006 files", result.Error);
        Assert.Contains("Advisory only", result.Error);
        Assert.DoesNotContain("source-only estimate", result.Error);
        using var zip = ZipFile.OpenRead(Zip);
        Assert.Equal(1006, zip.Entries.Count);
        Assert.Contains($"total {zip.Entries.Sum(entry => entry.Length)} bytes", result.Error);
        Assert.Contains($"largest file {zip.Entries.Max(entry => entry.Length)} bytes", result.Error);
    }

    [Fact]
    public void Universal_desktop_has_one_shared_story_and_each_split_runtime_is_self_contained()
    {
        var image = AddImages();
        const string css = ":root { --desktop-publish-test: loaded; }";
        AddStylesheet("themes/desktop.css", css);
        const string scriptPath = "scripts/nested/desktop.js";
        const string script = "export function mount() {}";
        AddScript(scriptPath, script);
        var publication = SplitBuilds();
        Assert.Equal(0, RunControlled(new UnreadableInput(), inputRedirected: true,
            publication: publication, args: ["-a", "--target", "desktop"]).Code);
        using (var zip = ZipFile.OpenRead(Zip))
        {
            AssertDesktopRoot(zip, "Publish");
            Assert.NotNull(zip.GetEntry("Publish/story.storypack"));
            Assert.DoesNotContain(zip.Entries, entry =>
                entry.FullName.EndsWith(".tale", StringComparison.Ordinal) ||
                entry.FullName.EndsWith(".talewright.yaml", StringComparison.Ordinal));
            Assert.DoesNotContain(zip.Entries, entry => PublishCommand.DesktopRuntimes.Any(runtime =>
                entry.FullName.StartsWith("Publish/internal/" + runtime + "/story/", StringComparison.Ordinal)));
            using (var pack = zip.GetEntry("Publish/story.storypack")!.Open())
            {
                var source = DesktopStoryPack.Read(pack);
                Assert.Contains("themes/desktop.css", source.StylesheetPaths);
                Assert.Equal([scriptPath], source.ScriptPaths);
            }
            using (var stylesheet = zip.GetEntry("Publish/story/themes/desktop.css")!.Open())
            using (var reader = new StreamReader(stylesheet))
                Assert.Equal(css, reader.ReadToEnd());
            using (var reader = new StreamReader(zip.GetEntry("Publish/story/" + scriptPath)!.Open()))
                Assert.Equal(script, reader.ReadToEnd());
            using var stream = zip.GetEntry("Publish/story/images/maps/camp.PNG")!.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            Assert.Equal(image, buffer.ToArray());
        }
        Assert.Equal(0, RunSplitControlled(new UnreadableInput(), inputRedirected: true, publication: publication).Code);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            using var zip = ZipFile.OpenRead(Path.Combine(SplitDirectory, $"publish-{runtime}.zip"));
            AssertDesktopRoot(zip, "Publish");
            Assert.NotNull(zip.GetEntry("Publish/internal/story.storypack"));
            Assert.NotNull(zip.GetEntry("Publish/internal/story/themes/desktop.css"));
            Assert.NotNull(zip.GetEntry("Publish/internal/story/" + scriptPath));
            Assert.NotNull(zip.GetEntry("Publish/internal/story/images/maps/camp.PNG"));
            Assert.DoesNotContain(zip.Entries, entry =>
                entry.FullName.EndsWith(".tale", StringComparison.Ordinal) ||
                entry.FullName.EndsWith(".talewright.yaml", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Desktop_publication_ignores_unused_unsafe_or_unsupported_images()
    {
        Directory.CreateDirectory(Path.Combine(Story, "images"));
        File.WriteAllText(Path.Combine(Story, "images", "unused#draft.png"), "not published");
        File.WriteAllText(Path.Combine(Story, "images", "unused.txt"), "not published");

        var result = RunControlled(new UnreadableInput(), inputRedirected: true,
            publication: SplitBuilds(), args: ["-a", "--target", "desktop"]);

        Assert.Equal(0, result.Code);
        using var archive = ZipFile.OpenRead(Zip);
        using var pack = archive.GetEntry("Publish/story.storypack")!.Open();
        var source = DesktopStoryPack.Read(pack);
        Assert.Empty(source.ImagePaths);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Generated_output_above_former_count_or_byte_ceiling_is_published(bool universal, bool fileCount)
    {
        var files = fileCount ? 20_001 : 1;
        var bytes = fileCount ? 1L : (universal ? 1024L : 512L) * 1024 * 1024 + 1;
        void AddPayload(string output)
        {
            for (var index = 0; index < files; index++)
            {
                using var file = File.Create(Path.Combine(output, $"payload-{index}.bin"));
                file.SetLength(bytes);
                file.Position = bytes - 1;
                file.WriteByte(0x7f);
            }
        }

        var publication = universal
            ? SplitBuilds((runtime, output) =>
            {
                if (runtime == PublishCommand.DesktopRuntimes[0]) AddPayload(output);
            })
            : PublishCommand.Operations.Default with
            {
                BuildHost = (working, _, _, _, _, _) =>
                {
                    var output = Path.Combine(working, "output");
                    Directory.CreateDirectory(output);
                    File.WriteAllText(Path.Combine(output, "index.html"), "<html></html>");
                    AddPayload(output);
                    return output;
                },
            };
        File.WriteAllText(Zip, "previous good output");
        var result = RunControlled(new UnreadableInput(), inputRedirected: true, publication: publication,
            args: ["-a", "--target", universal ? "desktop" : "web", "--force"]);
        Assert.Equal(0, result.Code);
        Assert.Contains("Published", result.Output);
        if (universal)
            Assert.Empty(result.Error);
        else
            Assert.Contains("Advisory only", result.Error);
        using var archive = ZipFile.OpenRead(Zip);
        var prefix = universal ? "Publish/internal/" + PublishCommand.DesktopRuntimes[0] + "/" : "";
        var payload = archive.Entries.Where(entry => entry.FullName.StartsWith(prefix + "payload-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(files, payload.Length);
        Assert.All(payload, entry => Assert.Equal(bytes, entry.Length));
        using var stream = archive.GetEntry(prefix + "payload-0.bin")!.Open();
        var buffer = new byte[81920];
        long read = 0;
        var last = -1;
        int count;
        while ((count = stream.Read(buffer)) > 0)
        {
            read += count;
            last = buffer[count - 1];
        }
        Assert.Equal(bytes, read);
        Assert.Equal(0x7f, last);
        if (universal)
        {
            Assert.NotNull(archive.GetEntry("Publish/story.storypack"));
            Assert.DoesNotContain(archive.Entries, entry =>
                entry.FullName.EndsWith(".tale", StringComparison.Ordinal) ||
                entry.FullName.EndsWith(".talewright.yaml", StringComparison.Ordinal));
        }
        else
        {
            Assert.NotNull(archive.GetEntry("story/story.talewright.yaml"));
        }
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Web_index_versions_each_staged_file_independently_of_text_only_edits()
    {
        var image = AddImages();
        File.WriteAllText(Path.Combine(Story, "unused.css"), ":root { --unused: true; }");
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (working, _, _, _, _, _) =>
            {
                var output = Path.Combine(working, "host-output");
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "index.html"), "Host");
                return output;
            },
        };
        Dictionary<string, string> Publish()
        {
            Assert.Equal(0, RunControlled(new UnreadableInput(), inputRedirected: true,
                publication: publication, args: ["-a", "--target", "web", "--force"]).Code);
            using var zip = ZipFile.OpenRead(Zip);
            using var indexStream = zip.GetEntry("story/index.json")!.Open();
            var index = JsonSerializer.Deserialize<Dictionary<string, string>>(indexStream)!;
            Assert.Equal(index.Keys.Order(), zip.Entries.Where(entry => entry.FullName.StartsWith("story/", StringComparison.Ordinal) &&
                entry.FullName != "story/index.json").Select(entry => entry.FullName["story/".Length..]).Order());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(image)), index["images/maps/camp.PNG"]);
            Assert.DoesNotContain("unused.css", index.Keys);
            return index;
        }
        var original = Publish();
        File.AppendAllText(Path.Combine(Story, "chapters", "main.tale"), "\n// Text-only update\n");
        var changed = Publish();
        Assert.Equal(original["images/maps/camp.PNG"], changed["images/maps/camp.PNG"]);
        Assert.NotEqual(original["chapters/main.tale"], changed["chapters/main.tale"]);
        Assert.DoesNotContain("images/notes.txt", changed.Keys);
        Assert.DoesNotContain("private-notes.txt", changed.Keys);
    }

    [Fact]
    public void Declared_stylesheets_are_copied_and_indexed_for_story_and_web_archives()
    {
        const string css = ":root { --published-theme-test: loaded; }";
        var stylesheet = AddStylesheet("themes/custom.css", css);

        var storyResult = RunControlled(new UnreadableInput(), inputRedirected: true);
        Assert.Equal(0, storyResult.Code);
        using (var storyArchive = ZipFile.OpenRead(Zip))
        using (var entry = storyArchive.GetEntry("themes/custom.css")!.Open())
        using (var reader = new StreamReader(entry))
            Assert.Equal(css, reader.ReadToEnd());

        var webResult = RunControlled(new UnreadableInput(), inputRedirected: true,
            args: ["-a", "--target", "web", "--force"]);
        Assert.Equal(0, webResult.Code);
        using var webArchive = ZipFile.OpenRead(Zip);
        using var stylesheetStream = webArchive.GetEntry("story/themes/custom.css")!.Open();
        using var stylesheetReader = new StreamReader(stylesheetStream);
        Assert.Equal(css, stylesheetReader.ReadToEnd());
        using var indexStream = webArchive.GetEntry("story/index.json")!.Open();
        var index = JsonSerializer.Deserialize<Dictionary<string, string>>(indexStream)!;
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(stylesheet))),
            index["themes/custom.css"]);
    }

    [Fact]
    public void Stylesheet_copy_failure_reports_publication_error_without_creating_an_archive()
    {
        AddStylesheet("themes/custom.css", ":root {}");
        var publication = TemplatePublication with
        {
            CopyFile = (source, destination) =>
            {
                if (source.EndsWith("custom.css", StringComparison.Ordinal))
                    throw new IOException("injected stylesheet copy failure");
                File.Copy(source, destination);
            },
        };

        var result = RunControlled(new UnreadableInput(), inputRedirected: true, publication: publication);

        Assert.Equal(2, result.Code);
        Assert.Contains(CliDiagnosticCodes.IoFailure, result.Error);
        Assert.Contains("Publication failed: injected stylesheet copy failure", result.Error);
        Assert.False(File.Exists(Zip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_declared_scripts_are_copied_and_web_indexes_their_bytes(bool web)
    {
        const string path = "scripts/nested/passage effects.js";
        const string script = "export function mount() { return { dispose() {} }; }\n";
        AddScript(path, script);
        File.WriteAllText(Path.Combine(Story, "scripts", "private.js"), "export {};");

        var args = web ? new[] { "-a", "--target", "web" } : [];
        Assert.Equal(0, RunControlled(new UnreadableInput(), inputRedirected: true, args: args).Code);
        using var archive = ZipFile.OpenRead(Zip);
        var prefix = web ? "story/" : "";
        using (var reader = new StreamReader(archive.GetEntry(prefix + path)!.Open()))
            Assert.Equal(script, reader.ReadToEnd());
        Assert.Null(archive.GetEntry(prefix + "scripts/private.js"));
        if (web)
        {
            using var indexStream = archive.GetEntry("story/index.json")!.Open();
            var index = JsonSerializer.Deserialize<Dictionary<string, string>>(indexStream)!;
            Assert.Equal(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script))), index[path]);
            Assert.DoesNotContain("scripts/private.js", index.Keys);
        }
    }

    [Fact]
    public void Script_copy_failure_reports_publication_error_without_creating_an_archive()
    {
        const string path = "scripts/broken.js";
        AddScript(path, "export function mount() {}");
        var publication = TemplatePublication with
        {
            CopyFile = (source, _) => throw new IOException($"could not copy {Path.GetFileName(source)}"),
        };

        var result = RunControlled(new UnreadableInput(), inputRedirected: true, publication: publication,
            args: ["-a", "--target", "web"]);

        Assert.Equal(2, result.Code);
        Assert.Contains(CliDiagnosticCodes.IoFailure, result.Error);
        Assert.Contains("Publication failed: could not copy broken.js", result.Error);
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public void Universal_desktop_publication_keeps_all_runtime_folders_and_launchers()
    {
        var builds = new List<string>();
        var publication = SplitBuilds((runtime, _) => builds.Add(runtime));
        var result = RunControlled(new UnreadableInput(), inputRedirected: true,
            publication: publication, args: ["-a", "--target", "desktop"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(PublishCommand.DesktopRuntimes, builds);
        using var archive = ZipFile.OpenRead(Zip);
        AssertDesktopRoot(archive, "Publish");
        var names = archive.Entries.Select(entry => entry.FullName["Publish/".Length..]).ToArray();
        Assert.Contains("start.cmd", names);
        Assert.Contains("start.sh", names);
        Assert.Contains("start.command", names);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            var executable = runtime.StartsWith("win-", StringComparison.Ordinal)
                ? "Talewright.Host.Desktop.exe" : "Talewright.Host.Desktop";
            Assert.Contains($"internal/{runtime}/{executable}", names);
            Assert.Contains($"internal/{runtime}/Talewright.Host.Desktop.pdb", names);
        }
        Assert.Contains("Publish.cmd", names);
        Assert.Contains("Publish.sh", names);
        Assert.Contains("Publish.command", names);
    }

    [Fact]
    public void Real_linux_x64_package_has_story_named_launcher_and_internal_layout()
    {
        var result = RunControlled(new UnreadableInput(), inputRedirected: true,
            args: ["-a", "--target", "desktop", "--runtime", "linux-x64"]);

        Assert.Equal(0, result.Code);
        using var archive = ZipFile.OpenRead(Zip);
        AssertDesktopRoot(archive, "Publish");
        Assert.NotNull(archive.GetEntry("Publish/Publish.sh"));
        Assert.NotNull(archive.GetEntry("Publish/internal/linux-x64/Talewright.Host.Desktop"));
        Assert.NotNull(archive.GetEntry("Publish/internal/story.storypack"));
        Assert.DoesNotContain(archive.Entries, entry =>
            entry.FullName.EndsWith(".tale", StringComparison.Ordinal) ||
            entry.FullName.EndsWith(".talewright.yaml", StringComparison.Ordinal));
        Assert.NotNull(archive.GetEntry("Publish/DEPLOYMENT.txt"));
        Assert.Null(archive.GetEntry("Publish/Talewright.Host.Desktop"));

        var extracted = Path.Combine(_root, "real-extracted");
        archive.ExtractToDirectory(extracted);
        using var shell = Process.Start(new ProcessStartInfo("sh")
        {
            ArgumentList = { "-n", Path.Combine(extracted, "Publish", "Publish.sh") },
            WorkingDirectory = _root,
            RedirectStandardError = true,
        });
        Assert.NotNull(shell);
        shell.WaitForExit();
        Assert.Equal(0, shell.ExitCode);
        Assert.True(File.Exists(Path.Combine(extracted, "Publish", "internal", "linux-x64", "Talewright.Host.Desktop")));
    }

    [Fact]
    public void Real_split_linux_archive_has_story_named_launcher_and_internal_layout()
    {
        var result = RunSplitControlled(new UnreadableInput(), inputRedirected: true);

        Assert.Equal(0, result.Code);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            using var archive = ZipFile.OpenRead(Path.Combine(SplitDirectory, $"publish-{runtime}.zip"));
            AssertDesktopRoot(archive, "Publish");
            var launcher = runtime.StartsWith("win-", StringComparison.Ordinal)
                ? "Publish.cmd"
                : runtime.StartsWith("osx-", StringComparison.Ordinal)
                    ? "Publish.command"
                    : "Publish.sh";
            Assert.NotNull(archive.GetEntry("Publish/" + launcher));
            var executable = runtime.StartsWith("win-", StringComparison.Ordinal)
                ? "Talewright.Host.Desktop.exe"
                : "Talewright.Host.Desktop";
            Assert.NotNull(archive.GetEntry($"Publish/internal/{runtime}/{executable}"));
            Assert.NotNull(archive.GetEntry("Publish/internal/story.storypack"));
        }
    }

    [Fact]
    public void Single_runtime_desktop_publication_keeps_root_apphost_without_universal_launchers()
    {
        var builds = new List<string>();
        var result = RunControlled(new UnreadableInput(), inputRedirected: true,
            publication: SplitBuilds((runtime, _) => builds.Add(runtime)),
            args: ["-a", "--target", "desktop", "--runtime", "linux-x64"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["linux-x64"], builds);
        using var archive = ZipFile.OpenRead(Zip);
        AssertDesktopRoot(archive, "Publish");
        var names = archive.Entries.Select(entry => entry.FullName["Publish/".Length..]).ToArray();
        Assert.Contains("Publish.sh", names);
        Assert.Contains("internal/linux-x64/Talewright.Host.Desktop", names);
        Assert.Contains("internal/linux-x64/Talewright.Host.Desktop.pdb", names);
        Assert.Contains("internal/story.storypack", names);
        Assert.DoesNotContain(names, name => name.EndsWith(".tale", StringComparison.Ordinal) ||
            name.EndsWith(".talewright.yaml", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name == "Talewright.Host.Desktop");
        Assert.DoesNotContain(names, name => name.StartsWith("start.", StringComparison.Ordinal));
    }

    [Fact]
    public void Desktop_archives_extract_into_separate_safe_story_named_folders()
    {
        var destination = Path.Combine(_root, "games");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "keep.txt"), "existing");
        foreach (var (title, folder) in new[] { ("First Game", "First Game"), ("Second/Game", "Second-Game") })
        {
            var manifest = new ManifestFaker("publish", title, "a");
            manifest.Character("player", "Tester");
            File.WriteAllText(Path.Combine(Story, "story.talewright.yaml"), manifest.Build(trailingNewline: true));
            var result = RunControlled(new UnreadableInput(), inputRedirected: true,
                publication: SplitBuilds(), args: ["-a", "--target", "desktop", "--runtime", "linux-x64", "--force"]);
            Assert.True(result.Code == 0, result.Error + result.Output);
            using var archive = ZipFile.OpenRead(Zip);
            AssertDesktopRoot(archive, folder);
            archive.ExtractToDirectory(destination);
            Assert.True(File.Exists(Path.Combine(destination, folder, folder + ".sh")));
            Assert.True(File.Exists(Path.Combine(destination, folder, "internal", "story.storypack")));
            Assert.False(File.Exists(Path.Combine(destination, folder, "internal", "story", "story.talewright.yaml")));
        }
        Assert.Equal("existing", File.ReadAllText(Path.Combine(destination, "keep.txt")));
        Assert.Single(Directory.GetFiles(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Extracted_linux_launcher_resolves_story_from_a_different_working_directory(bool universal)
    {
        if (!OperatingSystem.IsLinux()) return;

        var manifest = new ManifestFaker("publish", "A Game", "a");
        manifest.Character("player", "Tester");
        File.WriteAllText(Path.Combine(Story, "story.talewright.yaml"), manifest.Build(trailingNewline: true));
        var publication = SplitBuilds((runtime, output) =>
        {
            if (runtime.StartsWith("linux-", StringComparison.Ordinal))
                File.WriteAllText(Path.Combine(output, "Talewright.Host.Desktop"), "#!/bin/sh\nprintf '%s\\n' \"$@\"\n");
        });
        var args = universal
            ? new[] { "-a", "--target", "desktop" }
            : ["-a", "--target", "desktop", "--runtime", "linux-x64"];
        var result = RunControlled(new UnreadableInput(), inputRedirected: true, publication: publication, args: args);
        Assert.True(result.Code == 0, result.Error + result.Output);
        var extracted = Path.Combine(_root, "games");
        using (var archive = ZipFile.OpenRead(Zip))
        {
            AssertDesktopRoot(archive, "A Game");
            archive.ExtractToDirectory(extracted);
        }

        using var process = Process.Start(new ProcessStartInfo("sh")
        {
            ArgumentList = { Path.Combine(extracted, "A Game", "A Game.sh"), "test-argument" },
            WorkingDirectory = _root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        Assert.NotNull(process);
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        var storyPath = universal ? Path.Combine(extracted, "A Game", "story.storypack")
            : Path.Combine(extracted, "A Game", "internal", "story.storypack");
        Assert.Equal($"--no-library\n{storyPath}\ntest-argument\n", output);
    }

    [Fact]
    public void Split_publishes_one_runtime_archive_per_build_without_universal_launchers()
    {
        var builds = new List<string>();
        var archives = 0;
        var publication = SplitBuilds((runtime, _) => builds.Add(runtime)) with
        {
            CreateZip = (content, path) =>
            {
                archives++;
                PublishCommand.Operations.Default.CreateZip(content, path);
            },
        };

        var result = RunSplitControlled(new UnreadableInput(), inputRedirected: true, publication);

        Assert.Equal(0, result.Code);
        Assert.Equal(PublishCommand.DesktopRuntimes, builds);
        Assert.Equal(PublishCommand.DesktopRuntimes.Length, archives);
        AssertSplitSet(SplitDirectory);
        Assert.Contains("publish-linux-x64.zip", result.Output);
        using var linux = ZipFile.OpenRead(Path.Combine(SplitDirectory, "publish-linux-x64.zip"));
        Assert.Null(linux.GetEntry("Publish/start.sh"));
    }

    [Theory]
    [InlineData("", "Story")]
    [InlineData("  ", "Story")]
    [InlineData("A/B:C*D", "A-B-C-D")]
    [InlineData("CON", "_CON")]
    [InlineData("COM1", "_COM1")]
    [InlineData("..", "Story")]
    [InlineData("The Night Ferry", "The Night Ferry")]
    public void Desktop_launcher_names_are_safe_across_platforms(string title, string expected)
    {
        Assert.Equal(expected, PublishCommand.SafeDesktopName(title, "Story"));
    }

    [Fact]
    public void Split_requires_all_in_one_desktop_output_and_a_directory()
    {
        foreach (var args in new[]
        {
            new[] { "--split" },
            new[] { "-a", "--split", "--target", "web" },
            new[] { "-a", "--split", "--target", "desktop", "--runtime", "linux-x64" },
        })
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var result = CommandLine.Run(["publish", Story, "--output", SplitDirectory, .. args],
                output, error, new CliInput(new UnreadableInput(), true, true));
            Assert.Equal(2, result);
            Assert.Contains("--split requires", error.ToString());
            Assert.False(Directory.Exists(SplitDirectory));
        }

        var zipPath = Path.Combine(_root, "not-a-directory.zip");
        using var zipOutput = new StringWriter();
        using var zipError = new StringWriter();
        Assert.Equal(2, CommandLine.Run(
            ["publish", Story, "--output", zipPath, "-a", "--target", "desktop", "--split"],
            zipOutput, zipError, new CliInput(new UnreadableInput(), true, true)));
        Assert.Contains("directory, not a ZIP path", zipError.ToString());
    }

    [Fact]
    public void Split_noninteractive_collision_fails_before_build_and_preserves_all_outputs()
    {
        Directory.CreateDirectory(SplitDirectory);
        var existing = Path.Combine(SplitDirectory, "publish-win-x64.zip");
        File.WriteAllText(existing, "keep");
        var builds = 0;
        var result = RunSplitControlled(new UnreadableInput(), inputRedirected: true,
            SplitBuilds((_, _) => builds++));
        Assert.Equal(2, result.Code);
        Assert.Contains("--force", result.Error);
        Assert.Equal(0, builds);
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Single(Directory.GetFiles(SplitDirectory));
    }

    [Fact]
    public void Split_build_failure_preserves_existing_outputs_and_cleans_staged_archives()
    {
        Directory.CreateDirectory(SplitDirectory);
        var existing = Path.Combine(SplitDirectory, "publish-linux-x64.zip");
        File.WriteAllText(existing, "keep");
        var builds = 0;
        var successful = SplitBuilds();
        var publication = successful with
        {
            BuildHost = (working, target, runtime, story, output, error) =>
            {
                if (++builds == 4)
                {
                    throw new PublishCommand.PublishBuildException("controlled split build failure");
                }

                return successful.BuildHost(working, target, runtime, story, output, error);
            },
        };
        var result = RunSplitControlled(new StringReader("yes\n"), publication: publication);

        Assert.Equal(1, result.Code);
        Assert.Contains("controlled split build failure", result.Error);
        Assert.Equal(4, builds);
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Single(Directory.GetFiles(SplitDirectory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Split_decline_or_archive_failure_leaves_existing_files_untouched(bool failArchive)
    {
        Directory.CreateDirectory(SplitDirectory);
        var existing = Path.Combine(SplitDirectory, "publish-linux-x64.zip");
        File.WriteAllText(existing, "keep");
        var builds = 0;
        var archives = 0;
        var publication = SplitBuilds((_, _) => builds++) with
        {
            CreateZip = (content, path) =>
            {
                if (failArchive && ++archives == 4)
                {
                    File.WriteAllText(path, "partial");
                    throw new IOException("controlled split archive failure");
                }

                PublishCommand.Operations.Default.CreateZip(content, path);
            },
        };
        var result = RunSplitControlled(failArchive ? new StringReader("yes\n") : new StringReader("n\n"),
            publication: publication);

        Assert.Equal(2, result.Code);
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Empty(Directory.GetFiles(SplitDirectory, "*.tmp"));
        if (failArchive)
        {
            Assert.Contains("controlled split archive failure", result.Error);
            Assert.Equal(4, builds);
            Assert.Single(Directory.GetFiles(SplitDirectory, "*.zip"));
        }
        else
        {
            Assert.Contains("Publication cancelled", result.Error);
            Assert.Equal(0, builds);
        }
    }

    [Fact]
    public void Split_replacement_confirmation_covers_set_and_success_replaces_it()
    {
        Directory.CreateDirectory(SplitDirectory);
        var existing = Path.Combine(SplitDirectory, "publish-linux-x64.zip");
        File.WriteAllText(existing, "old");
        var result = RunSplitControlled(new StringReader("yes\n"), publication: SplitBuilds());
        Assert.Equal(0, result.Code);
        Assert.Contains("Replace all existing outputs?", result.Error);
        AssertSplitSet(SplitDirectory);
    }

    [Fact]
    public void Split_force_replaces_the_full_set_without_prompting()
    {
        Directory.CreateDirectory(SplitDirectory);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            File.WriteAllText(Path.Combine(SplitDirectory, $"publish-{runtime}.zip"), $"old:{runtime}");
        }

        var result = RunSplitControlled(new UnreadableInput(), inputRedirected: true,
            publication: SplitBuilds(), args: ["--force"]);

        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        AssertSplitSet(SplitDirectory);
    }

    [Fact]
    public void Split_force_does_not_inspect_existing_archive_contents()
    {
        Directory.CreateDirectory(SplitDirectory);
        var inaccessible = Path.Combine(SplitDirectory, "publish-linux-x64.zip");
        File.WriteAllText(inaccessible, "inaccessible");
        var publication = SplitBuilds() with
        {
            CaptureDestination = path =>
            {
                if (File.ReadAllText(path) == "inaccessible")
                {
                    throw new UnauthorizedAccessException("Existing archive cannot be read.");
                }

                return PublishCommand.Operations.Default.CaptureDestination(path);
            },
        };

        var result = RunSplitControlled(new UnreadableInput(), inputRedirected: true,
            publication: publication, args: ["--force"]);

        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        AssertSplitSet(SplitDirectory);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("mixed")]
    [InlineData("all-existing")]
    public void Split_installation_failure_rolls_back_existing_and_new_archives(string contents)
    {
        Directory.CreateDirectory(SplitDirectory);
        string[] existingRuntimes = contents switch
        {
            "empty" => [],
            "mixed" => ["win-x64"],
            "all-existing" => PublishCommand.DesktopRuntimes,
            _ => throw new ArgumentOutOfRangeException(nameof(contents)),
        };
        foreach (var runtime in existingRuntimes)
        {
            File.WriteAllText(Path.Combine(SplitDirectory, $"publish-{runtime}.zip"), $"old:{runtime}");
        }

        var installations = 0;
        var publication = SplitBuilds() with
        {
            MoveFile = (source, target) =>
            {
                if (source.EndsWith(".zip.tmp", StringComparison.Ordinal) && ++installations == 2)
                {
                    throw new IOException("controlled installation failure");
                }

                File.Move(source, target);
            },
        };
        var result = RunSplitControlled(new UnreadableInput(), inputRedirected: true,
            publication: publication, args: ["--force"]);

        Assert.Equal(2, result.Code);
        Assert.Contains("controlled installation failure", result.Error);
        Assert.Equal(2, installations);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            var path = Path.Combine(SplitDirectory, $"publish-{runtime}.zip");
            if (existingRuntimes.Contains(runtime))
            {
                Assert.Equal($"old:{runtime}", File.ReadAllText(path));
            }
            else
            {
                Assert.False(File.Exists(path), $"New archive '{runtime}' should have been rolled back.");
            }
        }
        Assert.Empty(Directory.GetFiles(SplitDirectory, "*.tmp"));
        Assert.Empty(Directory.GetFiles(SplitDirectory, "*.bak"));
    }

    [Theory]
    [InlineData("y\n")]
    [InlineData("YES\n")]
    [InlineData(" Yes \n")]
    public void Interactive_acceptance_replaces_existing_archive(string answer)
    {
        File.WriteAllText(Zip, "original");
        var result = RunControlled(new StringReader(answer));
        Assert.Equal(0, result.Code);
        Assert.Contains(Path.GetFullPath(Zip), result.Error);
        Assert.Contains("[y/N]", result.Error);
        Assert.DoesNotContain("Replace", result.Output);
        Assert.Contains("Published story archive:", result.Output);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.Equal(2, archive.Entries.Count);
    }

    [Theory]
    [InlineData("n\n")]
    [InlineData("\n")]
    [InlineData("")]
    [InlineData("maybe\n")]
    [InlineData("   \n")]
    public void Decline_default_eof_and_invalid_answer_preserve_artifact_before_any_build(string answer)
    {
        File.WriteAllText(Zip, "original");
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"), "=== a\n-> missing");
        var calls = 0;
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (_, _, _, _, _, _) => { calls++; throw new InvalidOperationException("Unexpected build"); },
            CreateZip = (_, _) => { calls++; throw new InvalidOperationException("Unexpected archive"); },
        };
        var result = RunControlled(new StringReader(answer), publication: publication, args: ["-a"]);
        Assert.Equal(2, result.Code);
        Assert.Equal(0, calls);
        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.Contains("Publication cancelled", result.Error);
        Assert.Empty(result.Output);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void Noninteractive_or_redirected_existing_destination_never_reads_input(
        bool inputRedirected, bool outputRedirected, bool explicitOption)
    {
        File.WriteAllText(Zip, "original");
        var result = RunControlled(new UnreadableInput(), inputRedirected, outputRedirected,
            args: explicitOption ? ["--non-interactive"] : []);
        Assert.Equal(2, result.Code);
        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.Contains("--force", result.Error);
        Assert.Contains("--output", result.Error);
        Assert.DoesNotContain("[y/N]", result.Error);
        Assert.Empty(result.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Redirected_prompt_stream_never_reads_input(bool force)
    {
        File.WriteAllText(Zip, "original");
        var result = RunControlled(new UnreadableInput(), errorRedirected: true,
            args: force ? ["--force"] : []);
        Assert.Equal(force ? 0 : 2, result.Code);
        Assert.DoesNotContain("[y/N]", result.Error);
        if (!force)
        {
            Assert.Equal("original", File.ReadAllText(Zip));
            Assert.Contains("--force", result.Error);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void Force_authorizes_replacement_without_reading_input(
        bool inputRedirected, bool outputRedirected, bool explicitOption)
    {
        File.WriteAllText(Zip, "original");
        var result = RunControlled(new UnreadableInput(), inputRedirected, outputRedirected,
            args: explicitOption ? ["--non-interactive", "--force"] : ["--force"]);
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.Equal(2, archive.Entries.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void New_destination_never_reads_input(bool inputRedirected, bool outputRedirected, bool explicitOption)
    {
        var result = RunControlled(new UnreadableInput(), inputRedirected, outputRedirected,
            args: explicitOption ? ["--non-interactive"] : []);
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        Assert.True(File.Exists(Zip));
    }

    [Fact]
    public void Injected_writer_api_never_prompts()
    {
        File.WriteAllText(Zip, "original");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CommandLine.Run(["publish", Story, "--output", Zip], output, error));
        Assert.Contains("--force", error.ToString());
        Assert.Equal("original", File.ReadAllText(Zip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_failure_preserves_approved_or_forced_destination(bool force)
    {
        File.WriteAllText(Zip, "original");
        string? working = null;
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (directory, _, _, _, _, _) =>
            {
                working = directory;
                throw new PublishCommand.PublishBuildException("controlled build failure");
            },
        };
        var result = RunControlled(force ? new UnreadableInput() : new StringReader("yes\n"),
            publication: publication, args: force ? ["-a", "--force"] : ["-a"]);
        Assert.Equal(1, result.Code);
        Assert.Contains("controlled build failure", result.Error);
        Assert.DoesNotContain("Published", result.Output);
        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        Assert.NotNull(working);
        Assert.False(Directory.Exists(working));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partial_archive_write_failure_preserves_destination_and_cleans_temporary_zip(bool force)
    {
        File.WriteAllText(Zip, "original");
        var publication = PublishCommand.Operations.Default with
        {
            CreateZip = (_, path) =>
            {
                File.WriteAllText(path, "partial archive");
                throw new IOException("controlled write failure");
            },
        };
        var result = RunControlled(force ? new UnreadableInput() : new StringReader("yes\n"),
            publication: publication, args: force ? ["--force"] : []);
        Assert.Equal(2, result.Code);
        Assert.Contains("controlled write failure", result.Error);
        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.DoesNotContain("Published", result.Output);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Failed_validation_after_approval_preserves_destination()
    {
        File.WriteAllText(Zip, "original");
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"), "=== a\n-> missing");
        var result = RunControlled(new StringReader("yes\n"));
        Assert.Equal(1, result.Code);
        Assert.Contains("TW2002", result.Output);
        Assert.Equal("original", File.ReadAllText(Zip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Destination_appearing_during_build_requires_force(bool force)
    {
        var result = RunControlled(new UnreadableInput(),
            publication: DuringArchive(() => File.WriteAllText(Zip, "other publisher")),
            args: force ? ["--force"] : []);
        Assert.Equal(force ? 0 : 2, result.Code);
        if (force)
        {
            using var archive = ZipFile.OpenRead(Zip);
            Assert.Equal(2, archive.Entries.Count);
        }
        else
        {
            Assert.Equal("other publisher", File.ReadAllText(Zip));
            Assert.DoesNotContain("Published", result.Output);
        }
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Theory]
    [InlineData("content")]
    [InlineData("metadata")]
    [InlineData("replace")]
    [InlineData("remove")]
    public void Approved_destination_changes_are_not_unrestricted_authorization(string change)
    {
        File.WriteAllText(Zip, "original");
        var modified = File.GetLastWriteTimeUtc(Zip);
        var result = RunControlled(new StringReader("yes\n"), publication: DuringArchive(() =>
        {
            switch (change)
            {
                case "content":
                    File.WriteAllText(Zip, "modified");
                    File.SetLastWriteTimeUtc(Zip, modified);
                    break;
                case "metadata":
                    File.SetLastWriteTimeUtc(Zip, modified.AddMinutes(1));
                    break;
                case "replace":
                    var other = Path.Combine(_root, "other.zip");
                    File.WriteAllText(other, "replacement");
                    File.Move(other, Zip, true);
                    break;
                case "remove":
                    File.Delete(Zip);
                    break;
            }
        }));
        Assert.Equal(2, result.Code);
        Assert.Contains(change == "remove" ? "disappeared" : "changed", result.Error);
        Assert.DoesNotContain("Published", result.Output);
        if (change == "remove")
        {
            Assert.False(File.Exists(Zip));
        }
        else
        {
            Assert.Equal(change == "content" ? "modified" : change == "replace" ? "replacement" : "original",
                File.ReadAllText(Zip));
        }
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Force_authorizes_destination_changes_during_build()
    {
        File.WriteAllText(Zip, "original");
        var result = RunControlled(new UnreadableInput(),
            publication: DuringArchive(() => File.WriteAllText(Zip, "other publisher")), args: ["--force"]);
        Assert.Equal(0, result.Code);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.Equal(2, archive.Entries.Count);
    }

    [Fact]
    public void Directory_appearing_at_commit_reports_move_failure_and_cleans_temporary_zip()
    {
        var result = RunControlled(new UnreadableInput(), publication: DuringArchive(() =>
        {
            Directory.CreateDirectory(Zip);
            File.WriteAllText(Path.Combine(Zip, "keep"), "other publisher");
        }), args: ["--force"]);
        Assert.Equal(2, result.Code);
        Assert.Contains("TWCLI002", result.Error);
        Assert.DoesNotContain("Published", result.Output);
        Assert.Equal("other publisher", File.ReadAllText(Path.Combine(Zip, "keep")));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_final_move_preserves_existing_destination(bool force)
    {
        File.WriteAllText(Zip, "original");
        var publication = PublishCommand.Operations.Default with
        {
            CreateZip = (content, path) =>
            {
                PublishCommand.Operations.Default.CreateZip(content, path);
                File.Delete(path);
            },
        };
        var result = RunControlled(force ? new UnreadableInput() : new StringReader("yes\n"),
            publication: publication, args: force ? ["--force"] : []);
        Assert.Equal(2, result.Code);
        Assert.Contains("TWCLI002", result.Error);
        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.DoesNotContain("Published", result.Output);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Default_publication_is_only_validated_story_files()
    {
        var result = Run();
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var zip = ZipFile.OpenRead(Zip);
        Assert.Equal(["chapters/main.tale", "story.talewright.yaml"], zip.Entries.Select(e => e.FullName).Order());
        using var stream = File.OpenRead(Zip);
        Assert.True(StoryCompiler.Compile(StorySource.FromZip(stream)).Success);
    }

    [Fact]
    public void Desktop_publication_accepts_hash_characters_in_story_text_filenames()
    {
        var original = Path.Combine(Story, "chapters", "main.tale");
        var hashNamed = Path.Combine(Story, "chapters", "main#1.tale");
        File.Move(original, hashNamed);

        var result = Run("-a", "--target", "desktop");

        Assert.True(result.Code == 0, result.Error);
        using var zip = ZipFile.OpenRead(Zip);
        Assert.Contains(zip.Entries, entry => entry.FullName.EndsWith("story.storypack", StringComparison.Ordinal));
    }

    [Fact]
    public void Split_configuration_and_images_survive_story_archive_and_generated_host_staging()
    {
        AddImages();
        Directory.CreateDirectory(Path.Combine(Story, "people"));
        File.WriteAllText(Path.Combine(Story, "story.talewright.yaml"),
            "game: { id: publish, title: Publish, start: a }\n");
        File.WriteAllText(Path.Combine(Story, "people", "player.talewright.yaml"),
            "characters: { player: { first-name: Split } }\nvars: { greeting: \"Hello\" }\n");
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"),
            "=== a\n{player:first-name}: {var:greeting}\n{image(\"maps/camp.PNG\", \"Camp\")}\n-> END");
        var folder = StorySource.FromDirectory(Story);
        Assert.True(StoryCompiler.Compile(folder).Success);
        var result = Run();
        Assert.Equal(0, result.Code);
        using (var stream = File.OpenRead(Zip))
        {
            var archive = StorySource.FromZip(stream);
            Assert.Equal(folder.Files.OrderBy(file => file.Key), archive.Files.OrderBy(file => file.Key));
            Assert.True(StoryCompiler.Compile(archive).Success);
            Assert.Contains("images/maps/camp.PNG", archive.ImagePaths);
        }
        File.Delete(Zip);
        var builds = 0;
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (working, _, _, staged, _, _) =>
            {
                var source = StorySource.FromDirectory(staged);
                Assert.Equal(folder.Files.OrderBy(file => file.Key), source.Files.OrderBy(file => file.Key));
                Assert.True(StoryCompiler.Compile(source).Success);
                Assert.Equal(File.ReadAllBytes(Path.Combine(Story, "images", "maps", "camp.PNG")),
                    File.ReadAllBytes(Path.Combine(staged, "images", "maps", "camp.PNG")));
                var output = Path.Combine(working, "output");
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "index.html"), "Test host");
                builds++;
                return output;
            },
        };
        result = RunControlled(new UnreadableInput(), inputRedirected: true, publication: publication,
            args: ["-a", "--target", "web"]);
        Assert.Equal(0, result.Code);
        Assert.Equal(1, builds);
    }

    private byte[] AddImages()
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x80];
        Directory.CreateDirectory(Path.Combine(Story, "images", "maps"));
        File.WriteAllBytes(Path.Combine(Story, "images", "maps", "camp.PNG"), bytes);
        File.WriteAllBytes(Path.Combine(Story, "images", "unused.webp"), bytes);
        File.WriteAllText(Path.Combine(Story, "images", "notes.txt"), "Private notes");
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"),
            "=== a\n{image(\"maps/camp.PNG\")}\n-> END");
        return bytes;
    }

    private string AddStylesheet(string path, string css)
    {
        var manifest = Path.Combine(Story, StorySource.ManifestFileName);
        File.AppendAllText(manifest, $"\ntheme:\n  stylesheets:\n    - {path}\n");
        var stylesheet = Path.Combine(Story, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(stylesheet)!);
        File.WriteAllText(stylesheet, css);
        return stylesheet;
    }

    private void AddScript(string path, string content)
    {
        File.AppendAllText(Path.Combine(Story, StorySource.ManifestFileName), $"\nscripts:\n  - {path}\n");
        var script = Path.Combine(Story, path);
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script, content);
    }

    [Fact]
    public void Story_zip_preserves_actual_image_bytes_and_compiles_after_loading()
    {
        var bytes = AddImages();
        var result = Run();
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var zip = ZipFile.OpenRead(Zip);
        Assert.Equal(["chapters/main.tale", "images/maps/camp.PNG", "images/unused.webp", "story.talewright.yaml"],
            zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        using var image = zip.GetEntry("images/maps/camp.PNG")!.Open();
        using var buffer = new MemoryStream();
        image.CopyTo(buffer);
        Assert.Equal(bytes, buffer.ToArray());
        using var stream = File.OpenRead(Zip);
        var source = StorySource.FromZip(stream);
        Assert.Equal(["images/maps/camp.PNG", "images/unused.webp"], source.ImagePaths.Order(StringComparer.Ordinal));
        var compiled = StoryCompiler.Compile(source);
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Equal("TW2014", Assert.Single(compiled.Diagnostics).Code);
    }

    [Theory]
    [InlineData("web", false, true)]
    [InlineData("desktop", false, true)]
    [InlineData("desktop", true, true)]
    [InlineData("web", false, false)]
    [InlineData("desktop", true, false)]
    public void Every_host_build_receives_a_compilable_staged_story(string target, bool split, bool images)
    {
        var bytes = images ? AddImages() : [];
        var builds = 0;
        var publication = SplitBuilds() with
        {
            BuildHost = (working, _, _, story, _, _) =>
            {
                builds++;
                var source = StorySource.FromDirectory(story);
                var result = StoryCompiler.Compile(source);
                Assert.True(result.Success, string.Join("\n", result.Diagnostics));
                if (images)
                {
                    Assert.Equal(2, source.ImagePaths.Count);
                    Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(story, "images", "maps", "camp.PNG")));
                    Assert.False(File.Exists(Path.Combine(story, "images", "notes.txt")));
                }
                else
                {
                    Assert.Empty(source.ImagePaths);
                    Assert.Empty(result.Diagnostics);
                }
                var output = Path.Combine(working, "output");
                Directory.CreateDirectory(output);
                return output;
            },
        };
        var published = split
            ? RunSplitControlled(new UnreadableInput(), inputRedirected: true, publication: publication)
            : RunControlled(new UnreadableInput(), inputRedirected: true, publication: publication,
                args: ["-a", "--target", target]);
        Assert.Equal(0, published.Code);
        Assert.Empty(published.Error);
        Assert.Equal(target == "desktop" ? PublishCommand.DesktopRuntimes.Length : 1, builds);
    }

    [Theory]
    [InlineData("missing.png", "TW2012")]
    [InlineData("../outside.png", "TW2010")]
    [InlineData("https://example.com/map.png", "TW2010")]
    [InlineData("map.bmp", "TW2011")]
    public void Invalid_image_references_prevent_export_before_building(string path, string code)
    {
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"),
            $"=== a\n{{image(\"{path}\", \"Map\")}}\n-> END");
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (_, _, _, _, _, _) => throw new InvalidOperationException("Invalid story must not build."),
        };
        foreach (var args in new[] { Array.Empty<string>(), new[] { "-a", "--target", "web" } })
        {
            var result = RunControlled(new UnreadableInput(), inputRedirected: true,
                publication: publication, args: args);
            Assert.Equal(1, result.Code);
            Assert.Contains(code, result.Output);
            Assert.False(File.Exists(Zip));
        }
    }

    [Fact]
    public void Image_symbolic_links_are_not_bundled()
    {
        if (OperatingSystem.IsWindows()) return;
        AddImages();
        File.CreateSymbolicLink(Path.Combine(Story, "images", "link.png"),
            Path.Combine(Story, "images", "maps", "camp.PNG"));
        var result = Run();
        Assert.Equal(2, result.Code);
        Assert.Contains("symbolic links", result.Error);
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public void Story_read_failure_escapes_paths_in_publish_errors()
    {
        if (OperatingSystem.IsWindows()) return;

        const string linkName = "bad\tlink.tale";
        File.CreateSymbolicLink(Path.Combine(Story, linkName), Path.Combine(Story, "chapters", "main.tale"));

        var result = Run();

        Assert.Equal(2, result.Code);
        Assert.Contains(@"bad\u0009link.tale", result.Error);
        Assert.False(result.Error.Contains(linkName, StringComparison.Ordinal));
        Assert.Empty(result.Output);
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public void Compiler_diagnostics_escape_terminal_controls_in_publish_output()
    {
        const string controls = "\u001B\u009B";
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"),
            $"=== a\n* [Go] -> END {controls}");

        var result = Run();

        Assert.Equal(1, result.Code);
        Assert.Contains(@"\u001B\u009B", result.Output);
        Assert.False(result.Output.Contains(controls, StringComparison.Ordinal));
        Assert.Contains("Publication failed: the story has compiler errors.", result.Error);
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public void Publication_does_not_treat_or_ship_generic_story_yaml_as_the_manifest()
    {
        File.WriteAllText(Path.Combine(Story, "story.yaml"), "id: other\ntitle: Other tool\n");
        Assert.Equal(0, Run().Code);
        using (var zip = ZipFile.OpenRead(Zip))
        {
            Assert.Equal(["chapters/main.tale", "story.talewright.yaml"], zip.Entries.Select(e => e.FullName).Order());
        }

        File.Delete(Zip);
        File.Delete(Path.Combine(Story, StorySource.ManifestFileName));
        var result = Run();
        Assert.Equal(1, result.Code);
        Assert.Contains("TW4002", result.Output + result.Error);
        Assert.Contains("story.talewright.yaml", result.Output + result.Error);
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public void All_target_builds_web_and_universal_desktop_once_after_validation()
    {
        var builds = new List<(string Target, string? Runtime)>();
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (working, target, runtime, story, output, error) =>
            {
                builds.Add((target, runtime));
                var host = Path.Combine(working, $"host-{target}-{runtime ?? "web"}");
                Directory.CreateDirectory(host);
                File.WriteAllText(Path.Combine(host, "host.txt"), runtime ?? "web");
                if (runtime is null && target == "desktop")
                {
                    foreach (var desktopRuntime in PublishCommand.DesktopRuntimes)
                    {
                        var runtimeDirectory = Path.Combine(host, desktopRuntime);
                        Directory.CreateDirectory(runtimeDirectory);
                        File.WriteAllText(Path.Combine(runtimeDirectory, "host.txt"), desktopRuntime);
                    }
                }
                return host;
            },
        };

        var result = RunAllControlled(new UnreadableInput(), inputRedirected: true, publication: publication);

        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        Assert.Contains(( "web", (string?)null), builds);
        Assert.Equal(PublishCommand.DesktopRuntimes.Length,
            builds.Count(build => build.Target == "desktop" && build.Runtime is not null));
        Assert.True(Directory.Exists(Path.Combine(AllDirectory, "web")));
        Assert.True(Directory.Exists(Path.Combine(AllDirectory, "desktop")));
        using var web = ZipFile.OpenRead(Path.Combine(AllDirectory, "web", "publish-web.zip"));
        Assert.NotNull(web.GetEntry("story/story.talewright.yaml"));
        using var desktop = ZipFile.OpenRead(Path.Combine(AllDirectory, "desktop", "publish-desktop.zip"));
        AssertDesktopRoot(desktop, "Publish");
        Assert.NotNull(desktop.GetEntry("Publish/Publish.sh"));
        Assert.NotNull(desktop.GetEntry("Publish/internal/linux-x64/host.txt"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void All_target_validation_failure_builds_nothing()
    {
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"), "=== a\n-> missing");
        var builds = 0;
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (_, _, _, _, _, _) =>
            {
                builds++;
                throw new InvalidOperationException("Validation must prevent all target builds.");
            },
        };

        var result = RunAllControlled(new UnreadableInput(), inputRedirected: true, publication: publication);

        Assert.Equal(1, result.Code);
        Assert.Equal(0, builds);
        Assert.False(Directory.Exists(AllDirectory));
    }

    [Fact]
    public void All_target_split_builds_desktop_archives_under_desktop_directory()
    {
        var builds = 0;
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (working, _, runtime, _, _, _) =>
            {
                builds++;
                var output = Path.Combine(working, $"output-{runtime}");
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "host.txt"), runtime);
                return output;
            },
        };

        var result = RunAllControlled(new UnreadableInput(), inputRedirected: true,
            publication: publication, args: ["--split"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(PublishCommand.DesktopRuntimes.Length + 1, builds);
        using var web = ZipFile.OpenRead(Path.Combine(AllDirectory, "web", "publish-web.zip"));
        Assert.NotNull(web.GetEntry("story/story.talewright.yaml"));
        var desktop = Path.Combine(AllDirectory, "desktop");
        Assert.Equal(PublishCommand.DesktopRuntimes.Length,
            Directory.GetFiles(desktop, "*.zip").Length);
        foreach (var runtime in PublishCommand.DesktopRuntimes)
        {
            using var archive = ZipFile.OpenRead(Path.Combine(desktop, $"publish-{runtime}.zip"));
            AssertDesktopRoot(archive, "Publish");
            Assert.NotNull(archive.GetEntry($"Publish/internal/{runtime}/host.txt"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void All_target_archives_prebuilt_web_and_desktop_templates(bool split)
    {
        var result = RunAllControlled(new UnreadableInput(), inputRedirected: true,
            publication: TemplatePublication, args: split ? ["--split"] : []);

        Assert.True(result.Code == 0, result.Error + result.Output);
        Assert.Equal(["publish-web.zip"], Directory.GetFiles(Path.Combine(AllDirectory, "web")).Select(Path.GetFileName));
        using var web = ZipFile.OpenRead(Path.Combine(AllDirectory, "web", "publish-web.zip"));
        Assert.Equal("<html>prebuilt web template</html>", ReadEntry(web, "index.html"));
        Assert.NotNull(web.GetEntry("story/story.talewright.yaml"));

        var desktopDirectory = Path.Combine(AllDirectory, "desktop");
        var names = split
            ? PublishCommand.DesktopRuntimes.Select(runtime => $"publish-{runtime}.zip").Order().ToArray()
            : ["publish-desktop.zip"];
        Assert.Equal(names, Directory.GetFiles(desktopDirectory).Select(Path.GetFileName).Order());
        if (split)
        {
            foreach (var runtime in PublishCommand.DesktopRuntimes)
            {
                using var desktop = ZipFile.OpenRead(Path.Combine(desktopDirectory, $"publish-{runtime}.zip"));
                AssertDesktopRoot(desktop, "Publish");
                var executable = runtime.StartsWith("win-", StringComparison.Ordinal)
                    ? "Talewright.Host.Desktop.exe" : "Talewright.Host.Desktop";
                Assert.Equal(runtime, ReadEntry(desktop, $"Publish/internal/{runtime}/{executable}"));
                Assert.NotNull(desktop.GetEntry("Publish/internal/story.storypack"));
            }
        }
        else
        {
            using var desktop = ZipFile.OpenRead(Path.Combine(desktopDirectory, "publish-desktop.zip"));
            AssertDesktopRoot(desktop, "Publish");
            Assert.NotNull(desktop.GetEntry("Publish/Publish.sh"));
            Assert.NotNull(desktop.GetEntry("Publish/story.storypack"));
            Assert.DoesNotContain(desktop.Entries, entry =>
                entry.FullName.EndsWith(".tale", StringComparison.Ordinal) ||
                entry.FullName.EndsWith(".talewright.yaml", StringComparison.Ordinal));
            foreach (var runtime in PublishCommand.DesktopRuntimes)
            {
                var executable = runtime.StartsWith("win-", StringComparison.Ordinal)
                    ? "Talewright.Host.Desktop.exe" : "Talewright.Host.Desktop";
                Assert.Equal(runtime, ReadEntry(desktop, $"Publish/internal/{runtime}/{executable}"));
            }
        }
    }

    [Fact]
    public void All_target_existing_output_requires_force_before_building()
    {
        Directory.CreateDirectory(Path.Combine(AllDirectory, "web"));
        File.WriteAllText(Path.Combine(AllDirectory, "web", "keep"), "keep");
        var builds = 0;
        var publication = PublishCommand.Operations.Default with
        {
            BuildHost = (_, _, _, _, _, _) =>
            {
                builds++;
                throw new InvalidOperationException("Existing output must prevent builds.");
            },
        };

        var result = RunAllControlled(new UnreadableInput(), inputRedirected: true, publication: publication);

        Assert.Equal(2, result.Code);
        Assert.Contains("--force", result.Error);
        Assert.Equal(0, builds);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(AllDirectory, "web", "keep")));
    }

    private PublishCommand.Operations AllBuilds(Action? onFirstBuild = null)
    {
        var first = true;
        return PublishCommand.Operations.Default with
        {
            BuildHost = (working, _, runtime, _, _, _) =>
            {
                if (first)
                {
                    first = false;
                    onFirstBuild?.Invoke();
                }
                var host = Path.Combine(working, "host-output");
                Directory.CreateDirectory(host);
                File.WriteAllText(Path.Combine(host, "host.txt"), runtime ?? "web");
                return host;
            },
        };
    }

    [Theory]
    [InlineData("yes\n", false, 0)]
    [InlineData("no\n", false, 2)]
    [InlineData("", true, 0)]
    public void All_target_overwrite_confirmation_and_force(string answer, bool force, int expected)
    {
        var web = Path.Combine(AllDirectory, "web");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "keep"), "original");

        var result = RunAllControlled(force ? new UnreadableInput() : new StringReader(answer),
            inputRedirected: force, publication: AllBuilds(), args: force ? ["--force"] : []);

        Assert.Equal(expected, result.Code);
        if (force)
            Assert.DoesNotContain("[y/N]", result.Error);
        else
            Assert.Contains("Replace all existing outputs?", result.Error);
        if (expected == 0)
        {
            using var webArchive = ZipFile.OpenRead(Path.Combine(web, "publish-web.zip"));
            Assert.NotNull(webArchive.GetEntry("story/story.talewright.yaml"));
            Assert.False(File.Exists(Path.Combine(web, "keep")));
            using var desktopArchive = ZipFile.OpenRead(Path.Combine(AllDirectory, "desktop", "publish-desktop.zip"));
            Assert.NotNull(desktopArchive.GetEntry("Publish/Publish.sh"));
        }
        else
        {
            Assert.Equal("original", File.ReadAllText(Path.Combine(web, "keep")));
            Assert.False(Directory.Exists(Path.Combine(AllDirectory, "desktop")));
        }
        Assert.Empty(Directory.GetDirectories(AllDirectory, ".talewright-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void All_target_does_not_replace_an_output_changed_or_created_during_build(bool initiallyExists)
    {
        var web = Path.Combine(AllDirectory, "web");
        if (initiallyExists)
        {
            Directory.CreateDirectory(web);
            File.WriteAllText(Path.Combine(web, "keep"), "original");
        }
        var publication = AllBuilds(() =>
        {
            Directory.CreateDirectory(web);
            File.WriteAllText(Path.Combine(web, "keep"), "other publisher");
        });

        var result = RunAllControlled(initiallyExists ? new StringReader("yes\n") : new UnreadableInput(),
            inputRedirected: !initiallyExists, publication: publication);

        Assert.Equal(2, result.Code);
        Assert.Contains("changed after approval", result.Error);
        Assert.Equal("other publisher", File.ReadAllText(Path.Combine(web, "keep")));
        Assert.False(Directory.Exists(Path.Combine(AllDirectory, "desktop")));
        Assert.Empty(Directory.GetDirectories(AllDirectory, ".talewright-*"));
    }

    [Fact]
    public void All_target_build_failure_preserves_outputs_and_cleans_staging()
    {
        var web = Path.Combine(AllDirectory, "web");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "keep"), "original");
        var builds = AllBuilds();
        var publication = builds with
        {
            BuildHost = (working, target, runtime, story, output, error) =>
            {
                Assert.StartsWith(AllDirectory + Path.DirectorySeparatorChar, working);
                if (target == "desktop")
                    throw new PublishCommand.PublishBuildException("controlled desktop failure");
                return builds.BuildHost(working, target, runtime, story, output, error);
            },
        };

        var result = RunAllControlled(new StringReader("yes\n"), publication: publication);

        Assert.Equal(1, result.Code);
        Assert.Contains("controlled desktop failure", result.Error);
        Assert.Equal("original", File.ReadAllText(Path.Combine(web, "keep")));
        Assert.False(Directory.Exists(Path.Combine(AllDirectory, "desktop")));
        Assert.Empty(Directory.GetDirectories(AllDirectory, ".talewright-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void All_target_archive_failure_preserves_outputs_and_cleans_staging(bool split)
    {
        var web = Path.Combine(AllDirectory, "web");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "keep"), "original");
        var builds = AllBuilds();
        var archives = 0;
        var publication = builds with
        {
            CreateZip = (content, path) =>
            {
                if (++archives == 2) throw new IOException("controlled archive failure");
                builds.CreateZip(content, path);
            },
        };

        var result = RunAllControlled(new StringReader("yes\n"), publication: publication,
            args: split ? ["--split"] : []);

        Assert.Equal(2, result.Code);
        Assert.Contains("controlled archive failure", result.Error);
        Assert.Equal("original", File.ReadAllText(Path.Combine(web, "keep")));
        Assert.False(Directory.Exists(Path.Combine(AllDirectory, "desktop")));
        Assert.Empty(Directory.GetFileSystemEntries(AllDirectory, ".talewright-*"));
    }

    [Fact]
    public void All_target_install_failure_rolls_back_existing_directory_and_file()
    {
        var web = Path.Combine(AllDirectory, "web");
        var desktop = Path.Combine(AllDirectory, "desktop");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "keep"), "original web");
        File.WriteAllText(desktop, "original desktop");
        var publication = AllBuilds() with
        {
            MoveDirectory = (source, target) =>
            {
                if (Path.GetFileName(source) == "desktop-output")
                    throw new IOException("controlled installation failure");
                Directory.Move(source, target);
            },
        };

        var result = RunAllControlled(new StringReader("yes\n"), publication: publication);

        Assert.Equal(2, result.Code);
        Assert.Contains("controlled installation failure", result.Error);
        Assert.Equal("original web", File.ReadAllText(Path.Combine(web, "keep")));
        Assert.Equal("original desktop", File.ReadAllText(desktop));
        Assert.Empty(Directory.GetFileSystemEntries(AllDirectory, ".talewright-*"));
    }

    [Fact]
    public void Existing_output_requires_force_and_failed_validation_preserves_it()
    {
        Assert.Equal(0, Run().Code);
        var before = File.ReadAllBytes(Zip);
        Assert.Equal(2, Run().Code);
        Assert.Equal(before, File.ReadAllBytes(Zip));
        File.WriteAllText(Path.Combine(Story, "chapters", "main.tale"), "=== a\n-> missing");
        Assert.Equal(1, Run("--force").Code);
        Assert.Equal(before, File.ReadAllBytes(Zip));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void All_target_rejects_zip_output_and_runtime()
    {
        using var zipOutput = new StringWriter();
        using var zipError = new StringWriter();
        Assert.Equal(2, CommandLine.Run(
            ["publish", Story, "--output", Zip, "-a", "--target", "all"],
            zipOutput, zipError, new CliInput(new UnreadableInput(), true, true)));
        Assert.Contains("directory, not a ZIP path", zipError.ToString());

        var runtimeResult = RunAllControlled(new UnreadableInput(), inputRedirected: true,
            args: ["--runtime", "linux-x64"]);
        Assert.Equal(2, runtimeResult.Code);
        Assert.Contains("--runtime cannot be combined", runtimeResult.Error);
    }

    [Theory]
    [InlineData("--a")]
    [InlineData("--target", "desktop")]
    [InlineData("-a", "--target", "linux-x64")]
    [InlineData("-a", "--target", "web", "--runtime", "win-x64")]
    [InlineData("-a", "--target", "desktop", "--runtime", "unsupported")]
    public void Invalid_flags_do_not_create_an_artifact(params string[] args)
    {
        var result = Run(args);
        Assert.Equal(2, result.Code);
        Assert.NotEmpty(result.Error + result.Output);
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public void Story_file_above_former_authoring_limit_can_be_published()
    {
        File.AppendAllText(Path.Combine(Story, "chapters", "main.tale"),
            "\n// " + new string('x', 5 * 1024 * 1024));

        var result = Run();
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var zip = ZipFile.OpenRead(Zip);
        Assert.True(zip.GetEntry("chapters/main.tale")!.Length > 5 * 1024 * 1024);
    }

    [Theory]
    [InlineData(1, 1_800_000)]
    [InlineData(12, 1_500_000)]
    public void Utf16_input_can_be_published_when_staged_utf8_exceeds_former_authoring_limits(int files, int characters)
    {
        Assert.Equal(0, Run().Code);
        for (var i = 0; i < files; i++)
        {
            File.WriteAllText(Path.Combine(Story, $"comment-{i}.tale"),
                "// " + new string('\u4E00', characters), Encoding.Unicode);
        }
        Assert.True(StoryCompiler.Compile(StorySource.FromDirectory(Story)).Success);
        var result = Run("--force");
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.True(archive.GetEntry("comment-0.tale")!.Length > characters * 2);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Symbolic_links_are_not_silently_bundled()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.CreateSymbolicLink(Path.Combine(Story, "linked.tale"), Path.Combine(Story, "chapters", "main.tale"));
        var result = Run();
        Assert.Equal(2, result.Code);
        Assert.Contains("symbolic links", result.Error);
        Assert.False(File.Exists(Zip));
    }

    public void Dispose()
    {
        _templateHttpClient.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}

using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using System.Buffers;
using System.IO.Compression;
using MessagePack;

namespace Talewright.Talemark.Tests;

public sealed class StorySourceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"talewright-source-test-{Guid.NewGuid():N}");

    private static readonly StorySource.ArchiveLimits FormerArchiveLimits = new(1_000, 5L * 1024 * 1024, 50L * 1024 * 1024);

    public StorySourceTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Desktop_story_pack_round_trips_text_and_image_catalogue()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: round-trip\ntitle: Round Trip",
            ["chapters/main.tale"] = "=== start\nHello.",
            ["characters/guide.talewright.yaml"] = "name: Guide",
        }, ["images/camp.png", "images/maps/camp.PNG"]);

        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, source);
        buffer.Position = 0;
        var loaded = DesktopStoryPack.Read(buffer);

        Assert.Equal(source.Files, loaded.Files);
        Assert.True(source.ImagePaths.SetEquals(loaded.ImagePaths));
    }

    [Fact]
    public void Desktop_story_pack_round_trips_unicode_across_chunk_boundaries()
    {
        var text = new string('a', 81917) + "😀" + new string('b', 81919);
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "",
            ["main.tale"] = text,
            ["boundary.tale"] = new string('x', 16383) + "😀",
        });
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, source);
        buffer.Position = 0;
        Assert.Equal(source.Files, DesktopStoryPack.Read(buffer).Files);
    }

    [Fact]
    public void Desktop_story_pack_payload_is_valid_messagepack()
    {
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "hello 😀",
        }, scriptPaths: ["scripts/scene effects.js"]));
        buffer.Position = 16;
        using var gzip = new GZipStream(buffer, CompressionMode.Decompress);
        using var payload = new MemoryStream();
        gzip.CopyTo(payload);
        var reader = new MessagePackReader(new ReadOnlySequence<byte>(payload.ToArray()));
        Assert.Equal(5, reader.ReadArrayHeader());
        Assert.Equal(5, reader.ReadInt32());
        Assert.Equal(1, reader.ReadArrayHeader());
        Assert.Equal(2, reader.ReadArrayHeader());
        Assert.Equal(1, reader.ReadArrayHeader());
        Assert.Equal(StorySource.ManifestFileName, reader.ReadString());
        Assert.Equal(1, reader.ReadArrayHeader());
        Assert.Equal("hello 😀", reader.ReadString());
        Assert.Equal(0, reader.ReadArrayHeader());
        Assert.Equal(0, reader.ReadArrayHeader());
        Assert.Equal(1, reader.ReadArrayHeader());
        Assert.Equal(1, reader.ReadArrayHeader());
        Assert.Equal("scripts/scene effects.js", reader.ReadString());
        Assert.True(reader.End);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Earlier_desktop_story_packs_load_without_scripts(int version)
    {
        var payload = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(payload);
        writer.WriteArrayHeader(version);
        writer.Write(version);
        writer.WriteArrayHeader(1);
        writer.WriteArrayHeader(2);
        writer.WriteArrayHeader(1);
        writer.Write(StorySource.ManifestFileName);
        writer.WriteArrayHeader(1);
        writer.Write("game:\n  id: earlier-pack");
        writer.WriteArrayHeader(0);
        if (version == 4)
        {
            writer.WriteArrayHeader(1);
            writer.WriteArrayHeader(1);
            writer.Write("themes/earlier.css");
        }
        writer.Flush();

        var source = DesktopStoryPack.Read(new MemoryStream(PackPayload(payload.WrittenSpan.ToArray())));

        Assert.Equal("game:\n  id: earlier-pack", source.Files[StorySource.ManifestFileName]);
        Assert.Equal(version == 4 ? ["themes/earlier.css"] : Array.Empty<string>(), source.StylesheetPaths);
        Assert.Empty(source.ScriptPaths);
    }

    [Fact]
    public void Desktop_story_pack_ignores_unused_unsafe_or_unsupported_images()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: image-filter",
        }, [
            "images/camp.png",
            "images/unused#draft.png",
            "images/unused.txt",
            "private-notes.txt",
        ]);

        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, source);
        buffer.Position = 0;
        var loaded = DesktopStoryPack.Read(buffer);

        Assert.Equal(["images/camp.png"], loaded.ImagePaths);
    }

    [Fact]
    public void Desktop_story_pack_rejects_truncated_malformed_and_missing_manifest_packs()
    {
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: damaged",
        }));
        var bytes = buffer.ToArray();

        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(new MemoryStream(bytes[..(bytes.Length / 2)])));

        Array.Fill<byte>(bytes, 0, 0, 8);
        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(new MemoryStream(bytes)));

        using var missingManifest = new MemoryStream();
        DesktopStoryPack.Write(missingManifest, new StorySource(new Dictionary<string, string>
        {
            ["main.tale"] = "Hello.",
        }));
        missingManifest.Position = 0;
        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(missingManifest));
    }

    [Fact]
    public void Desktop_story_pack_preserves_hash_characters_in_text_paths()
    {
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: hash",
            ["chapters/main#1.tale"] = "=== start\nHello.",
        }));

        buffer.Position = 0;
        var loaded = DesktopStoryPack.Read(buffer);
        Assert.Equal("=== start\nHello.", loaded.Files["chapters/main#1.tale"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void Desktop_story_pack_rejects_a_missing_gzip_footer(int removedBytes)
    {
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: damaged",
            ["main.tale"] = "Hello.",
        }));
        var bytes = buffer.ToArray();

        Assert.Throws<InvalidDataException>(() =>
            DesktopStoryPack.Read(new MemoryStream(bytes[..^removedBytes])));
    }

    [Fact]
    public void Desktop_story_pack_rejects_a_corrupted_gzip_payload()
    {
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: damaged",
            ["main.tale"] = "Hello.",
        }));
        var bytes = buffer.ToArray();
        bytes[26] ^= 0xff;

        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void Desktop_story_pack_rejects_an_out_of_range_payload_length()
    {
        using var buffer = new MemoryStream();
        DesktopStoryPack.Write(buffer, new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "id: damaged",
        }));
        var bytes = buffer.ToArray();
        Array.Fill(bytes, byte.MaxValue, 8, 8);

        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void Desktop_story_pack_rejects_a_declared_string_length_without_allocating_it()
    {
        // [version, [[path chunks, text chunks]], images], with a forged str32 chunk.
        var bytes = PackPayload([0x93, 0x03, 0x91, 0x92, 0x91, 0xdb, 0xff, 0xff, 0xff, 0xff]);
        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(new MemoryStream(bytes)));
    }

    [Theory]
    [InlineData(new byte[] { 0x93, 0x04, 0x90, 0x90 })]
    [InlineData(new byte[] { 0x93, 0x03, 0x91, 0x92, 0x91, 0xa1, 0xff })]
    [InlineData(new byte[] { 0x93, 0x03, 0x91, 0x92, 0x91 })]
    [InlineData(new byte[] { 0x93, 0x03, 0x91, 0x92, 0x91, 0xc0 })]
    [InlineData(new byte[] { 0x93, 0x03, 0x91, 0x92, 0x91, 0xc1 })]
    [InlineData(new byte[] { 0x93, 0x03, 0xdd, 0xff, 0xff, 0xff, 0xff })]
    [InlineData(new byte[] { 0x93, 0x03, 0x90, 0x90, 0x01 })]
    public void Desktop_story_pack_rejects_invalid_messagepack_payloads(byte[] payload)
    {
        var bytes = PackPayload(payload);
        Assert.Throws<InvalidDataException>(() => DesktopStoryPack.Read(new MemoryStream(bytes)));
    }

    private static byte[] PackPayload(byte[] payload)
    {
        using var buffer = new MemoryStream();
        buffer.Write("TWRPACK1"u8);
        Span<byte> length = stackalloc byte[8];
        BitConverter.TryWriteBytes(length, (ulong)payload.Length);
        buffer.Write(length);
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(payload);
        return buffer.ToArray();
    }

    [Fact]
    public void Archive_text_accounting_includes_actual_fragment_encoding_and_bom_bytes()
    {
        using var buffer = new MemoryStream();
        long expected = 0;
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in new[] { StorySource.ManifestFileName, "main.tale", "characters/guide.talewright.yaml" })
            {
                var bytes = System.Text.Encoding.Unicode.GetPreamble()
                    .Concat(System.Text.Encoding.Unicode.GetBytes("configuration text")).ToArray();
                using var entry = output.CreateEntry("wrapped/" + path).Open();
                entry.Write(bytes);
                expected += bytes.Length;
            }
            using var ignored = output.CreateEntry("wrapped/unrelated.yml").Open();
            ignored.Write([1, 2, 3]);
        }
        buffer.Position = 0;
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        var source = StorySource.FromZip(archive, out _, out var expandedTextBytes);
        Assert.Equal(expected, expandedTextBytes);
        Assert.Equal(3, source.Files.Count);
        Assert.All(source.Files.Values, value => Assert.Equal("configuration text", value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("wrapped/")]
    public void Caller_owned_archive_maps_images_relative_to_the_same_source_root(string prefix)
    {
        using var buffer = new MemoryStream();
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in new[] { StorySource.ManifestFileName, "main.tale",
                "characters/guide.talewright.yaml", "unrelated.yaml", "unrelated.yml" })
            {
                using var writer = new StreamWriter(output.CreateEntry(prefix + path).Open());
                writer.Write(path);
            }
            using var image = output.CreateEntry(prefix + "images/camp.png").Open();
            image.Write([1, 2, 3]);
        }
        buffer.Position = 0;
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
        var source = StorySource.FromZip(archive, out var images);

        Assert.Equal(3, source.Files.Count);
        Assert.Equal("characters/guide.talewright.yaml", source.Files["characters/guide.talewright.yaml"]);
        Assert.Equal(["images/camp.png"], source.ImagePaths);
        Assert.Same(archive.GetEntry(prefix + "images/camp.png"), images["images/camp.png"]);
        using (var actual = images["images/camp.png"].Open())
            Assert.Equal(1, actual.ReadByte());
        archive.Dispose();
        buffer.Position = 0;
        var sourceOnly = StorySource.FromZip(buffer);
        Assert.Equal(source.Files.OrderBy(pair => pair.Key), sourceOnly.Files.OrderBy(pair => pair.Key));
        Assert.True(source.ImagePaths.SetEquals(sourceOnly.ImagePaths));
        Assert.True(buffer.CanRead);
        Assert.Throws<ObjectDisposedException>(() => images["images/camp.png"].Open());
    }

    [Theory]
    [InlineData("", "images/camp.png")]
    [InlineData("wrapped/", "wrapped/images/camp.png")]
    public void Duplicate_normalized_archive_image_members_are_rejected_instead_of_selecting_ambiguous_bytes(
        string prefix, string duplicate)
    {
        using var buffer = new MemoryStream();
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            output.CreateEntry(prefix + StorySource.ManifestFileName);
            output.CreateEntry(prefix + "images/camp.png");
            output.CreateEntry(duplicate);
        }
        buffer.Position = 0;
        Assert.Contains("duplicate", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(buffer)).Message);
    }

    [Theory]
    [InlineData("images/../camp.png")]
    [InlineData("/images/camp.png")]
    [InlineData("images\\camp.png")]
    [InlineData("images//camp.png")]
    [InlineData("images/./camp.png")]
    [InlineData("images/camp.png?query")]
    [InlineData("https://example.test/camp.png")]
    [InlineData("../characters/guide.talewright.yaml")]
    [InlineData("images//")]
    [InlineData("/")]
    [InlineData("wrapped\\images\\camp.png")]
    public void Unsafe_archive_members_have_explicit_diagnostics(string path)
    {
        using var buffer = new MemoryStream();
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            output.CreateEntry(path);
        buffer.Position = 0;
        var error = Assert.Throws<InvalidDataException>(() => StorySource.FromZip(buffer));
        Assert.Contains("Unsafe story archive member", error.Message);
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void Unsafe_raw_alias_is_rejected_before_normalized_duplicate_detection()
    {
        using var buffer = new MemoryStream();
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            output.CreateEntry("images/camp.png");
            output.CreateEntry("images\\camp.png");
        }
        buffer.Position = 0;
        Assert.Contains("Unsafe story archive member", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(buffer)).Message);
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(1_001)]
    public void Directory_story_file_count_is_not_an_authoring_ceiling(int count)
    {
        for (var i = 0; i < count; i++)
        {
            File.WriteAllText(Path.Combine(_root, $"{i}.tale"), "");
        }

        Assert.Equal(count, StorySource.FromDirectory(_root).Files.Count);
    }

    [Fact]
    public void Directory_accepts_files_and_total_text_above_former_authoring_bounds()
    {
        var text = new string('x', 5 * 1024 * 1024);
        for (var i = 0; i < 10; i++)
        {
            var name = i == 9 ? "shared.talewright.yaml" : $"{i}.tale";
            File.WriteAllText(Path.Combine(_root, name), text);
        }

        Assert.Equal(10, StorySource.FromDirectory(_root).Files.Count);
        File.WriteAllText(Path.Combine(_root, "extra.tale"), "x");
        Assert.Equal(11, StorySource.FromDirectory(_root).Files.Count);
        File.AppendAllText(Path.Combine(_root, "0.tale"), "x");
        Assert.Equal(text.Length + 1, StorySource.FromDirectory(_root).Files["0.tale"].Length);
    }

    [Fact]
    public void Directory_and_zip_preserve_stream_reader_bom_and_malformed_input_behavior()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["utf16.tale"] = [0xFF, 0xFE, (byte)'h', 0, (byte)'i', 0],
            ["malformed.tale"] = [0xC3, 0x28],
        };
        foreach (var (path, bytes) in files)
        {
            File.WriteAllBytes(Path.Combine(_root, path), bytes);
        }

        var directorySource = StorySource.FromDirectory(_root);
        using var zipBuffer = new MemoryStream();
        using (var archive = new ZipArchive(zipBuffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in files)
            {
                using var entry = archive.CreateEntry(path).Open();
                entry.Write(bytes);
            }
        }

        zipBuffer.Position = 0;
        var zipSource = StorySource.FromZip(zipBuffer);

        foreach (var source in new[] { directorySource, zipSource })
        {
            Assert.Equal("hi", source.Files["utf16.tale"]);
            Assert.Equal("\uFFFD(", source.Files["malformed.tale"]);
        }
    }

    [Fact]
    public void Zip_expanded_limits_are_enforced_while_reading_entry_bytes()
    {
        using var oversizedFile = new MemoryStream();
        using (var archive = new ZipArchive(oversizedFile, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("nested/large.talewright.yaml").Open();
            WriteBytes(entry, 5L * 1024 * 1024 + 1);
        }

        oversizedFile.Position = 0;
        Assert.Contains("5 MiB", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(oversizedFile, FormerArchiveLimits)).Message);

        using var oversizedTotal = new MemoryStream();
        using (var archive = new ZipArchive(oversizedTotal, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < 11; index++)
            {
                var name = index == 10 ? "nested/config.talewright.yaml" : $"{index}.tale";
                using var entry = archive.CreateEntry(name).Open();
                WriteBytes(entry, index == 10 ? 1 : 5L * 1024 * 1024);
            }
        }

        oversizedTotal.Position = 0;
        Assert.Contains("50 MiB", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(oversizedTotal, FormerArchiveLimits)).Message);
    }

    [Fact]
    public void Directory_accepts_64_levels_and_rejects_65()
    {
        var path = _root;
        for (var i = 0; i < 64; i++)
        {
            path = Path.Combine(path, "d");
        }

        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "main.tale"), "Text");
        Assert.Single(StorySource.FromDirectory(_root).Files);
        Directory.CreateDirectory(Path.Combine(path, "d"));
        Assert.Contains("64 levels", Assert.Throws<InvalidDataException>(() => StorySource.FromDirectory(_root)).Message);
    }

    [Fact]
    public void Recursive_loading_retains_all_content_and_configuration_in_one_scope()
    {
        File.WriteAllText(Path.Combine(_root, StorySource.ManifestFileName), Manifest);
        var chapter = Path.Combine(_root, "chapter");
        Directory.CreateDirectory(chapter);
        File.WriteAllText(Path.Combine(chapter, "main.tale"), Tale);
        File.WriteAllText(Path.Combine(chapter, "people.talewright.yaml"), "characters: { guide: { first-name: Bea } }");
        File.WriteAllText(Path.Combine(chapter, StorySource.ManifestFileName), "characters: { hidden: { first-name: Invalid } }");
        var source = StorySource.FromDirectory(_root);
        Assert.Equal(4, source.Files.Count);
        Assert.Contains("chapter/main.tale", source.Files.Keys);
        Assert.Contains("chapter/people.talewright.yaml", source.Files.Keys);
        Assert.Contains("chapter/story.talewright.yaml", source.Files.Keys);
        var error = Assert.Single(StoryCompiler.Compile(source).Diagnostics, diagnostic => diagnostic.Code == "TW4002");
        Assert.Equal(new SourceLocation("chapter/story.talewright.yaml", 1, 1), error.Location);
        File.Delete(Path.Combine(chapter, StorySource.ManifestFileName));
        Assert.True(StoryCompiler.Compile(StorySource.FromDirectory(_root)).Success);
    }

    private const string Manifest = "game:\n  id: canonical\n  title: Canonical\n  start: start\n  ruleset: { base: none }\ncharacters:\n  player:\n    first-name: Tester\n";
    private const string Tale = "=== start\nHello.\n-> END\n";

    [Fact]
    public void Manifest_filename_is_the_canonical_talewright_name() =>
        Assert.Equal("story.talewright.yaml", StorySource.ManifestFileName);

    [Fact]
    public void Title_extraction_uses_game_title_without_a_legacy_root_fallback()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "title: Legacy title\n",
        });

        Assert.Null(source.ReadTitle());
    }

    [Fact]
    public void Directory_loads_canonical_manifest_and_reports_extra_root_configuration()
    {
        Directory.CreateDirectory(Path.Combine(_root, "chapters"));
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), Manifest);
        File.WriteAllText(Path.Combine(_root, "chapters", "main.tale"), Tale);
        File.WriteAllText(Path.Combine(_root, "chapters", "characters.talewright.yaml"), "characters: {guide: {first-name: Guide}}\n");
        File.WriteAllText(Path.Combine(_root, "story.yaml"), "title: Unrelated\n");
        File.WriteAllText(Path.Combine(_root, "other.talewright.yaml"), "title: Not a manifest\n");

        var source = StorySource.FromDirectory(_root);

        Assert.Equal(["chapters/characters.talewright.yaml", "chapters/main.tale", "other.talewright.yaml", "story.talewright.yaml"],
            source.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Canonical", source.ReadTitle());
        var diagnostic = Assert.Single(StoryCompiler.Compile(source).Diagnostics, d => d.Code == "TW4002");
        Assert.Equal(new SourceLocation("other.talewright.yaml", 1, 1), diagnostic.Location);
    }

    [Fact]
    public void Zip_loads_extra_root_configuration_and_reports_it()
    {
        using var zip = new MemoryStream(Talewright.Testing.TestArchives.Create([
            new("story.talewright.yaml", Manifest),
            new("extra.talewright.yaml", "title: Extra\n"),
            new("chapters/characters.talewright.yaml", "characters: {guide: {first-name: Guide}}\n"),
            new("main.tale", Tale),
        ]));

        var source = StorySource.FromZip(zip);
        Assert.Contains("extra.talewright.yaml", source.Files.Keys);
        Assert.Contains("chapters/characters.talewright.yaml", source.Files.Keys);
        var diagnostic = Assert.Single(StoryCompiler.Compile(source).Diagnostics, d => d.Code == "TW4002");
        Assert.Equal(new SourceLocation("extra.talewright.yaml", 1, 1), diagnostic.Location);
    }

    [Fact]
    public void Nested_story_manifest_cannot_declare_game_or_establish_a_second_story()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["chapter/story.talewright.yaml"] = "game: {id: nested, title: Nested, start: nested}\n",
            ["chapters/main.tale"] = Tale,
        });

        var diagnostic = Assert.Single(StoryCompiler.Compile(source).Diagnostics, d => d.Code == "TW4002");
        Assert.Equal(new SourceLocation("chapter/story.talewright.yaml", 1, 1), diagnostic.Location);
    }

    [Fact]
    public void Directory_with_only_generic_story_yaml_reports_missing_canonical_manifest()
    {
        File.WriteAllText(Path.Combine(_root, "story.yaml"), Manifest);
        File.WriteAllText(Path.Combine(_root, "main.tale"), Tale);

        var source = StorySource.FromDirectory(_root);

        Assert.Null(source.ReadTitle());
        var diagnostic = Assert.Single(StoryCompiler.Compile(source).Diagnostics, d => d.Code == "TW4002");
        Assert.Contains("story.talewright.yaml", diagnostic.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MyStory/")]
    public void Zip_loads_canonical_manifest_at_root_or_in_single_wrapping_folder(string prefix)
    {
        using var zip = new MemoryStream(Talewright.Testing.TestArchives.Create([
            new($"{prefix}story.talewright.yaml", Manifest),
            new($"{prefix}chapters/main.tale", Tale),
            new($"{prefix}story.yaml", "title: Unrelated\n"),
        ]));

        var source = StorySource.FromZip(zip);

        Assert.Equal(["chapters/main.tale", "story.talewright.yaml"], source.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Canonical", source.ReadTitle());
        Assert.True(StoryCompiler.Compile(source).Success);
    }

    [Fact]
    public void Zip_with_only_generic_story_yaml_reports_missing_canonical_manifest()
    {
        using var zip = new MemoryStream(Talewright.Testing.TestArchives.Create([
            new("MyStory/story.yaml", Manifest),
            new("MyStory/main.tale", Tale),
        ]));

        var source = StorySource.FromZip(zip);

        Assert.Equal(["MyStory/main.tale"], source.Files.Keys);
        Assert.Contains(StoryCompiler.Compile(source).Diagnostics, d => d.Code == "TW4002");
    }

    [Fact]
    public void In_memory_image_catalogue_is_an_ordinal_snapshot_separate_from_text()
    {
        var images = new List<string> { "images/map.png", "images/Map.png" };
        var source = new StorySource(new Dictionary<string, string> { ["main.tale"] = Tale }, images);
        images.Clear();

        Assert.Equal(["images/Map.png", "images/map.png"], source.ImagePaths.Order(StringComparer.Ordinal));
        Assert.False(source.ImagePaths.Contains("images/MAP.png"));
        Assert.Single(source.Files);
        Assert.Empty(new StorySource(new Dictionary<string, string>()).ImagePaths);
    }

    [Theory]
    [InlineData("")]
    [InlineData("WrappedStory/")]
    public void Directory_zip_and_in_memory_image_lookup_agree(string prefix)
    {
        var files = new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = Tale,
            ["images/maps/old_map-v2.png"] = "not decoded as an image",
            ["images/maps/old_map-v2.webp"] = "not decoded as an image",
            ["images/unused.gif"] = "unsupported format",
            ["other.png"] = "not in images/",
        };
        foreach (var (path, text) in files)
        {
            var fullPath = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, text);
        }

        using var zip = new MemoryStream(Talewright.Testing.TestArchives.Create(
            files.Select(file => new KeyValuePair<string, string>(prefix + file.Key, file.Value))
                .Concat(prefix.Length == 0 ? [] : new[]
                {
                    new KeyValuePair<string, string>("images/outside-wrapper.png", "outside wrapper"),
                    new KeyValuePair<string, string>("OtherStory/images/other.png", "other story"),
                })));
        string[] expectedPaths = ["images/maps/old_map-v2.png", "images/maps/old_map-v2.webp", "images/unused.gif"];
        var memory = new StorySource(files.Where(f => f.Key is "main.tale" or StorySource.ManifestFileName)
            .ToDictionary(), expectedPaths);
        foreach (var source in new[] { StorySource.FromDirectory(_root), StorySource.FromZip(zip), memory })
        {
            Assert.Equal(expectedPaths, source.ImagePaths.Order(StringComparer.Ordinal));
            Assert.Equal(["main.tale", StorySource.ManifestFileName], source.Files.Keys.Order(StringComparer.Ordinal));
            Assert.True(StoryCompiler.Compile(source).Success);

            var diagnostics = new DiagnosticBag();
            var location = new SourceLocation("main.tale", 2, 1);
            var result = StoryImageResolver.Resolve(source, "maps/old_map-v2", null, location, diagnostics);
            Assert.Equal(new ResolvedStoryImage("images/maps/old_map-v2.png", "old map v2"), result);
            Assert.Equal(["TW2013", "TW2014"], diagnostics.Items.Select(d => d.Code));
            Assert.All(diagnostics.Items, diagnostic => Assert.Equal(location, diagnostic.Location));
        }
    }

    [Fact]
    public void Recursive_image_directories_remain_in_the_story_catalogue()
    {
        var directory = Path.Combine(_root, "images", "maps");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "map.png"), [0, 255, 0]);
        Assert.Equal(["images/maps/map.png"], StorySource.FromDirectory(_root).ImagePaths);
    }

    [Fact]
    public void Mixed_asset_catalogues_compile_equivalently_from_folder_zip_and_memory()
    {
        var files = new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest +
                "theme: {stylesheets: [styles/base.css]}\nscripts: [scripts/z-hook.JS, scripts/a-hook.js]\n",
            ["main.tale"] = "=== start\n{image(\"map.png\", \"Map\")}\n-> END",
        };
        string[] images = ["images/map.png"];
        string[] stylesheets = ["styles/base.css"];
        string[] scripts = ["scripts/z-hook.JS", "scripts/a-hook.js"];
        var members = files.Concat(images.Concat(stylesheets).Concat(scripts)
            .Select(path => KeyValuePair.Create(path, "throw new Error('not executed');")));
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in members)
            {
                var diskPath = Path.Combine(_root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(diskPath)!);
                File.WriteAllText(diskPath, text);
                using var member = new StreamWriter(archive.CreateEntry($"wrapped/{path}").Open());
                member.Write(text);
            }
        }

        buffer.Position = 0;
        string? fingerprint = null;
        foreach (var source in new[]
        {
            StorySource.FromDirectory(_root), StorySource.FromZip(buffer), new StorySource(files, images, stylesheets, scripts),
        })
        {
            Assert.True(source.Assets.ImagePaths.SetEquals(images));
            Assert.True(source.Assets.StylesheetPaths.SetEquals(stylesheets));
            Assert.True(source.Assets.ScriptPaths.SetEquals(scripts));
            Assert.False(source.Assets.ScriptPaths.Contains("scripts/z-hook.js"));
            Assert.Equal(files.Keys.Order(StringComparer.Ordinal), source.Files.Keys.Order(StringComparer.Ordinal));
            var result = StoryCompiler.Compile(source);
            Assert.Empty(result.Diagnostics);
            Assert.NotNull(result.Story);
            Assert.Equal(scripts, result.Story.Scripts);
            Assert.Equal(stylesheets, result.Story.Theme.Stylesheets);
            fingerprint ??= result.Story.ContentFingerprint;
            Assert.Equal(fingerprint, result.Story.ContentFingerprint);
        }
    }

    [Fact]
    public void Zip_asset_entries_map_wrapped_scripts_to_their_story_paths()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var manifest = new StreamWriter(archive.CreateEntry($"wrapped/{StorySource.ManifestFileName}").Open()))
                manifest.Write(Manifest + "scripts: [scripts/hook.js]\n");
            using (var tale = new StreamWriter(archive.CreateEntry("wrapped/main.tale").Open()))
                tale.Write("=== start\nHello.\n-> END");
            using var script = new StreamWriter(archive.CreateEntry("wrapped/scripts/hook.js").Open());
            script.Write("export function mount() {}");
        }

        buffer.Position = 0;
        using var read = new ZipArchive(buffer, ZipArchiveMode.Read);
        var source = StorySource.FromZipWithAssets(read, out _, out _, out var scripts);

        var entry = Assert.Single(scripts);
        Assert.Equal("scripts/hook.js", entry.Key);
        Assert.Equal("wrapped/scripts/hook.js", entry.Value.FullName);
        Assert.Equal(["scripts/hook.js"], source.ScriptPaths);
        Assert.DoesNotContain("scripts/hook.js", source.Files.Keys);
    }

    [Fact]
    public void Stylesheet_catalogues_exclude_css_bytes_and_match_folder_zip_and_memory_sources()
    {
        var styles = Path.Combine(_root, "styles");
        Directory.CreateDirectory(styles);
        File.WriteAllText(Path.Combine(styles, "base.css"), "body {}");
        File.WriteAllText(Path.Combine(styles, "dark.CSS"), "body {}");
        var directory = StorySource.FromDirectory(_root);
        Assert.Equal(["styles/base.css", "styles/dark.CSS"], directory.StylesheetPaths.Order(StringComparer.Ordinal));
        Assert.Empty(directory.Files);

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var css = new StreamWriter(archive.CreateEntry("wrapped/styles/base.css").Open()))
                css.Write("body {}");
            using (var css = new StreamWriter(archive.CreateEntry("wrapped/styles/dark.CSS").Open()))
                css.Write("body {}");
            using (var manifest = new StreamWriter(archive.CreateEntry($"wrapped/{StorySource.ManifestFileName}").Open()))
                manifest.Write(Manifest);
        }

        buffer.Position = 0;
        var zipped = StorySource.FromZip(buffer);
        Assert.Equal(directory.StylesheetPaths.Order(StringComparer.Ordinal), zipped.StylesheetPaths.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(zipped.Files.Keys, path => path.EndsWith(".css", StringComparison.OrdinalIgnoreCase));

        var paths = new List<string> { "styles/base.css", "styles/dark.CSS" };
        var memory = new StorySource(new Dictionary<string, string>(), stylesheetPaths: paths);
        paths.Clear();
        Assert.Equal(directory.StylesheetPaths.Order(StringComparer.Ordinal), memory.StylesheetPaths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Direct_stylesheet_catalogues_reject_unsafe_and_duplicate_paths()
    {
        var files = new Dictionary<string, string>();
        Assert.Throws<InvalidDataException>(() =>
            new StorySource(files, stylesheetPaths: ["styles/../base.css"]));
        Assert.Throws<InvalidDataException>(() =>
            new StorySource(files, stylesheetPaths: ["styles/base.css", "styles/base.css"]));
        Assert.Throws<InvalidDataException>(() =>
            new StorySource(files, stylesheetPaths: ["styles/base.scss"]));
        Assert.Throws<InvalidDataException>(() =>
            new StorySource(files, stylesheetPaths: [string.Join('/', Enumerable.Repeat("d", 65)) + "/base.css"]));
    }

    [Fact]
    public void Script_catalogues_exclude_module_bytes_and_match_folder_zip_and_memory_sources()
    {
        var scripts = Path.Combine(_root, "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "ambient-audio.js"), "throw new Error('not executed');");
        var effects = Path.Combine(_root, "effects");
        Directory.CreateDirectory(effects);
        File.WriteAllText(Path.Combine(effects, "passage-effects.JS"), "throw new Error('not executed');");

        var directory = StorySource.FromDirectory(_root);
        string[] expectedPaths = ["effects/passage-effects.JS", "scripts/ambient-audio.js"];
        Assert.Equal(expectedPaths, directory.ScriptPaths.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(directory.Files.Keys, path => path.EndsWith(".js", StringComparison.OrdinalIgnoreCase));

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var script = new StreamWriter(archive.CreateEntry("wrapped/scripts/ambient-audio.js").Open()))
                script.Write("throw new Error('not executed');");
            using (var script = new StreamWriter(archive.CreateEntry("wrapped/effects/passage-effects.JS").Open()))
                script.Write("throw new Error('not executed');");
            using (var manifest = new StreamWriter(archive.CreateEntry($"wrapped/{StorySource.ManifestFileName}").Open()))
                manifest.Write(Manifest);
        }

        buffer.Position = 0;
        var zipped = StorySource.FromZip(buffer);
        Assert.Equal(expectedPaths, zipped.ScriptPaths.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(zipped.Files.Keys, path => path.EndsWith(".js", StringComparison.OrdinalIgnoreCase));

        var paths = new List<string>(expectedPaths);
        var memory = new StorySource(new Dictionary<string, string>(), scriptPaths: paths);
        paths.Clear();
        Assert.Equal(expectedPaths, memory.ScriptPaths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Direct_script_catalogues_reject_unsafe_duplicate_and_excessively_nested_paths()
    {
        var files = new Dictionary<string, string>();
        foreach (var path in new[]
        {
            "scripts/../worker.js", "/scripts/worker.js", "C:/scripts/worker.js",
            "https://example.test/worker.js", @"scripts\worker.js", "scripts/worker.js?version=1",
            "scripts/worker.js#draft", "scripts/worker.mjs",
        })
        {
            Assert.Throws<InvalidDataException>(() =>
                new StorySource(files, scriptPaths: [path]));
        }

        Assert.Throws<InvalidDataException>(() =>
            new StorySource(files, scriptPaths: ["scripts/worker.js", "scripts/worker.js"]));
        Assert.Throws<InvalidDataException>(() =>
            new StorySource(files, scriptPaths: [string.Join('/', Enumerable.Repeat("d", 65)) + "/worker.js"]));
    }

    [Fact]
    public void Zip_script_catalogues_reject_duplicate_members_links_and_excessive_nesting()
    {
        using var duplicate = new MemoryStream();
        using (var archive = new ZipArchive(duplicate, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("scripts/worker.js");
            archive.CreateEntry("scripts/worker.js");
        }
        duplicate.Position = 0;
        Assert.Contains("duplicate", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(duplicate)).Message);

        using var symbolicLink = new MemoryStream();
        using (var archive = new ZipArchive(symbolicLink, ZipArchiveMode.Create, leaveOpen: true))
        {
            var script = archive.CreateEntry("scripts/worker.js");
            script.ExternalAttributes = unchecked((int)0xA1FF0000);
        }
        symbolicLink.Position = 0;
        Assert.Contains("symbolic links", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(symbolicLink)).Message);

        using var nested = new MemoryStream();
        using (var archive = new ZipArchive(nested, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry(string.Join('/', Enumerable.Repeat("d", 65)) + "/worker.js");
        nested.Position = 0;
        Assert.Contains("64 levels", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(nested)).Message);
    }

    [Fact]
    public void Zip_stylesheet_catalogues_reject_duplicate_members_links_and_excessive_nesting()
    {
        using var duplicate = new MemoryStream();
        using (var archive = new ZipArchive(duplicate, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("styles/base.css");
            archive.CreateEntry("styles/base.css");
        }
        duplicate.Position = 0;
        Assert.Contains("duplicate", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(duplicate)).Message);

        using var symbolicLink = new MemoryStream();
        using (var archive = new ZipArchive(symbolicLink, ZipArchiveMode.Create, leaveOpen: true))
        {
            var css = archive.CreateEntry("styles/base.css");
            css.ExternalAttributes = unchecked((int)0xA1FF0000);
        }
        symbolicLink.Position = 0;
        Assert.Contains("symbolic links", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(symbolicLink)).Message);

        using var nested = new MemoryStream();
        using (var archive = new ZipArchive(nested, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry(string.Join('/', Enumerable.Repeat("d", 65)) + "/base.css");
        nested.Position = 0;
        Assert.Contains("64 levels", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(nested)).Message);
    }

    [Fact]
    public void Binary_images_are_not_read_as_text_or_subject_to_text_size_limits()
    {
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        using (var image = File.Create(Path.Combine(_root, "images", "map.png")))
        {
            image.SetLength(5 * 1024 * 1024 + 1);
        }

        var directory = StorySource.FromDirectory(_root);
        Assert.Empty(directory.Files);
        Assert.Equal("images/map.png", Assert.Single(directory.ImagePaths));

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var image = archive.CreateEntry("images/map.png").Open();
            image.Write(new byte[5 * 1024 * 1024 + 1]);
        }

        buffer.Position = 0;
        var zipped = StorySource.FromZip(buffer);
        Assert.Empty(zipped.Files);
        Assert.Equal("images/map.png", Assert.Single(zipped.ImagePaths));
    }

    [Fact]
    public void Zip_image_folder_case_is_not_normalized_into_safe_lookup_targets()
    {
        using var zip = new MemoryStream(Talewright.Testing.TestArchives.Create([
            new("Images/map.png", ""),
            new("images/", ""),
        ]));
        var source = StorySource.FromZip(zip);
        var diagnostics = new DiagnosticBag();
        Assert.Null(StoryImageResolver.Resolve(source, "map.png", "Map.", new("main.tale", 2, 1), diagnostics));
        Assert.Equal("TW2012", Assert.Single(diagnostics.Items).Code);
    }

    [Fact]
    public void Unix_backslashes_in_filenames_are_not_mistaken_for_directory_separators()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        File.WriteAllBytes(Path.Combine(_root, "images", @"maps\map.png"), [0, 255]);

        var source = StorySource.FromDirectory(_root);
        Assert.Equal(@"images/maps\map.png", Assert.Single(source.ImagePaths));
        var diagnostics = new DiagnosticBag();
        Assert.Null(StoryImageResolver.Resolve(source, "maps/map.png", "Map.", new("main.tale", 2, 1), diagnostics));
        Assert.Equal("TW2012", Assert.Single(diagnostics.Items).Code);
    }

    [Fact]
    public void Directory_image_symbolic_links_are_rejected()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        var target = Path.Combine(_root, "outside.png");
        File.WriteAllBytes(target, [0, 255]);
        File.CreateSymbolicLink(Path.Combine(_root, "images", "map.png"), target);

        Assert.Contains("symbolic links", Assert.Throws<InvalidDataException>(() => StorySource.FromDirectory(_root)).Message);
    }

    [Fact]
    public void Zip_image_symbolic_links_are_rejected_without_reading_their_target()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var image = archive.CreateEntry("images/map.png");
            image.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var writer = new StreamWriter(image.Open());
            writer.Write("../outside.png");
        }

        buffer.Position = 0;
        Assert.Contains("symbolic links", Assert.Throws<InvalidDataException>(() => StorySource.FromZip(buffer)).Message);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void WriteBytes(Stream output, long count)
    {
        var buffer = new byte[8192];
        while (count > 0)
        {
            var length = (int)Math.Min(count, buffer.Length);
            output.Write(buffer, 0, length);
            count -= length;
        }
    }
}

"""Regression checks for release identity, package boundaries, and Pages paths."""

import json
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
from zipfile import ZipFile, ZipInfo

SCRIPTS = Path(__file__).resolve().parents[1] / ".github/scripts"
sys.path.insert(0, str(SCRIPTS))
from package_version import version_from_tag
from publish_samples import normalize_base_path, publish_command
from verify_packages import (
    ENGINE_ASSEMBLIES, ENGINE_FRAMEWORKS, MAP_ASSETS, PLAYER_ASSETS, smoke, verify,
    verify_desktop_archive, verify_web_identity,
)
import ui_test_image_plan


class ReleaseVersionTests(unittest.TestCase):
    def test_supported_versions(self):
        for version in ["0.1.0", "1.2.3", "1.0.0-preview.1", "1.0.0-rc.0",
                        "1.0.0-alpha-beta.12", "1.0.0-001a"]:
            with self.subTest(version=version):
                self.assertEqual(version_from_tag("v" + version), version)

    def test_invalid_tags_fail(self):
        for tag in ["1.2.3", "v1.2", "v01.2.3", "v1.02.3", "v1.2.03",
                    "v1.2.3-", "v1.2.3-a..1", "v1.2.3-01", "v1.2.3-a.00",
                    "v1.2.3+build.1", "v1.2.3\n", "v1.2.3/extra", "v1.2.3-$(echo bad)"]:
            with self.subTest(tag=tag), self.assertRaises(ValueError):
                version_from_tag(tag)

    def test_cli_errors_are_nonzero_not_fallback_versions(self):
        for arguments in [["--tag", "v1"], ["--ci", "0"], ["--ci", "-1"]]:
            result = subprocess.run([sys.executable, SCRIPTS / "package_version.py", *arguments],
                                    capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertEqual(result.stdout, "")
            self.assertIn("error:", result.stderr)

    def test_ci_version_is_explicitly_prerelease(self):
        result = subprocess.run([sys.executable, SCRIPTS / "package_version.py", "--ci", "42"],
                                capture_output=True, text=True, check=True)
        self.assertEqual(result.stdout.strip(), "0.0.0-ci.42")


class PagesPathTests(unittest.TestCase):
    def test_root_and_subfolder(self):
        for value, expected in [("", "/"), ("/", "/"), ("/talewright", "/talewright/"),
                                ("/talewright/", "/talewright/")]:
            self.assertEqual(normalize_base_path(value), expected)

    def test_invalid_paths_fail(self):
        for value in ["relative", "//host", "/../repo", "/./repo", "/repo?query", '/repo"><script>']:
            with self.subTest(value=value), self.assertRaises(ValueError):
                normalize_base_path(value)


class PlayerBuildIdentityTests(unittest.TestCase):
    ROOT = Path(__file__).resolve().parents[1]

    def test_hosted_publish_pins_the_date_and_passes_only_an_explicit_version(self):
        from datetime import datetime, timezone
        now = datetime(2026, 1, 31, 23, 59, tzinfo=timezone.utc)
        dev = publish_command("out", now=now)
        self.assertIn("-p:TalewrightBuildDate=2026-01-31", dev)
        self.assertFalse(any(argument.startswith("-p:Version=") for argument in dev))
        self.assertIn("-p:Version=1.0.0-preview.1", publish_command("out", "1.0.0-preview.1", now))

    def test_publish_rejects_an_invalid_version(self):
        result = subprocess.run([sys.executable, SCRIPTS / "publish_samples.py", "--base-path", "/",
                                 "--output", "unused", "--version", "1.0"], capture_output=True, text=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("vMAJOR.MINOR.PATCH", result.stderr)

    def test_only_release_versions_replace_the_dev_identity(self):
        for arguments, expected in [([], "dev"), (["-p:Version=0.0.0-ci.42"], "dev"),
                                    (["-p:Version=1.0.0-preview.1"], "1.0.0-preview.1"),
                                    (["-p:Version=1.2.3"], "1.2.3")]:
            with self.subTest(arguments=arguments):
                result = subprocess.run(["dotnet", "msbuild", "player/src/Talewright.Player",
                                         "-getProperty:TalewrightBuildVersion", *arguments],
                                        cwd=self.ROOT, capture_output=True, text=True, check=True)
                self.assertEqual(result.stdout.strip(), expected)

    def test_published_web_identity_requires_complete_matching_fields(self):
        identity = {"version": "1.2.3", "commit": "abc1234", "date": "2025-01-02"}
        verify_web_identity(identity, "1.2.3")
        verify_web_identity({**identity, "version": "dev"}, "0.0.0-ci.42")
        for invalid in (None, {}, {**identity, "version": "dev"}, {**identity, "commit": ""},
                        {**identity, "date": None}, {**identity, "extra": "value"}):
            with self.subTest(identity=invalid), self.assertRaisesRegex(ValueError, "build identity"):
                verify_web_identity(invalid, "1.2.3")


class RepositoryLayoutTests(unittest.TestCase):
    ROOT = Path(__file__).resolve().parents[1]

    def test_engine_package_uses_the_Talemark_compiler_identity(self):
        self.assertIn("Talewright.Talemark", ENGINE_ASSEMBLIES)
        self.assertEqual(7, len(ENGINE_ASSEMBLIES))

    def test_engine_package_frameworks_match_the_build(self):
        project = ET.parse(self.ROOT / "Directory.Build.props")
        frameworks = project.find(".//TalewrightLibraryTargetFrameworks").text.split(";")
        self.assertEqual(("net10.0", "net11.0"), ENGINE_FRAMEWORKS)
        self.assertEqual(tuple(frameworks), ENGINE_FRAMEWORKS)

    def test_both_hosts_embed_all_bundled_story_files(self):
        samples = self.ROOT / "samples"
        expected = {
            path.resolve()
            for path in samples.rglob("*")
            if path.is_file()
            and (path.suffix in {".tale", ".yaml"} or "images" in path.relative_to(samples).parts)
        }
        self.assertTrue(expected)
        for host in ("web", "desktop"):
            with self.subTest(host=host):
                directory = self.ROOT / "apps" / host
                project = ET.parse(next(directory.glob("*.csproj")))
                actual = {
                    path.resolve()
                    for resource in project.findall(".//EmbeddedResource")
                    for pattern in resource.attrib["Include"].replace("\\", "/").split(";")
                    for path in directory.glob(pattern)
                }
                self.assertEqual(expected, actual)

    def test_cli_does_not_ship_runner_sources_with_prebuilt_template_publishing(self):
        directory = self.ROOT / "tooling/cli/src/Talewright.Cli"
        project = ET.parse(directory / "Talewright.Cli.csproj")
        shipped = [item.attrib.get("Link", "") for item in project.findall(".//None")]
        self.assertFalse(any(link.startswith((
            "publish-assets/web/", "publish-assets/desktop/", "publish-assets/standalone/",
        )) for link in shipped))
        self.assertTrue(any(link.startswith("publish-assets/player/") for link in shipped))
        self.assertTrue(any(link.startswith("publish-assets/launchers/") for link in shipped))


class DebuggerIsolationTests(unittest.TestCase):
    ROOT = Path(__file__).resolve().parents[1]
    DEBUGGER = ROOT / "tooling/debugger/src/Talewright.Debugger"

    def test_debugger_renders_scenes_through_the_player_components(self):
        forbidden_components = re.compile(r"<\s*(?:DocumentView|StoryChoices|StoryPassage|CharacterSheet)\b")
        for component in self.DEBUGGER.rglob("*.razor"):
            with self.subTest(component=component.relative_to(self.ROOT)):
                self.assertNotRegex(component.read_text(), forbidden_components)

        for name in ("SceneViewer.razor", "MapInspectorPane.razor"):
            with self.subTest(component=name):
                source = (self.DEBUGGER / name).read_text()
                self.assertIn("<ReaderPresentation>", source)
                self.assertIn("<StoryStage ", source)

        self.assertIn("<DebuggerWorkspace ", (self.DEBUGGER / "Workbench.razor").read_text())
        self.assertIn("<ReaderSettingsDialog ", (self.DEBUGGER / "DebuggerWorkspace.razor").read_text())
        self.assertFalse(any(self.DEBUGGER.rglob("ReaderSettingsDialog.razor")))

    def test_debugger_styles_are_isolated_and_never_target_player_classes(self):
        stylesheets = [
            path for path in self.DEBUGGER.rglob("*.css")
            if not {"bin", "obj"} & set(path.relative_to(self.DEBUGGER).parts)
        ]
        for stylesheet in stylesheets:
            source = stylesheet.read_text()
            with self.subTest(stylesheet=stylesheet.relative_to(self.ROOT)):
                self.assertNotIn("::deep", source)
                self.assertNotRegex(source, r"\.tw-[A-Za-z0-9_-]+")

        global_styles = (self.DEBUGGER / "wwwroot/debugger.css").read_text()
        selectors = re.findall(r"([^{}]+)\{[^{}]*\}", global_styles)
        for group in selectors:
            for selector in group.split(","):
                with self.subTest(selector=selector.strip()):
                    self.assertIn(selector.strip(), {"html", "body", "app"})


class PackageBoundaryTests(unittest.TestCase):
    def test_native_cli_archive_checks_debugger_player_assets(self):
        script = (Path(__file__).resolve().parents[1] / ".github/scripts/package_cli.sh").read_text()
        for asset in (
            "debug-host/debug-assets/Talewright.Debugger.styles.css",
            "debug-host/publish-assets/player/talewright.css",
            "debug-host/publish-assets/player/Preferences/PlayerPreferences.js",
            "debug-host/publish-assets/player/Preferences/PlayerPreferencesBootstrap.js",
            "debug-host/publish-assets/player/Components/ReaderSettingsDialog.razor.js",
            "debug-host/publish-assets/player/Components/MediaView.razor.js",
            "publish-assets/player/Components/ReaderSettingsDialog.razor.js",
        ):
            with self.subTest(asset=asset):
                self.assertIn(asset, script)

    def test_engine_consumer_restores_supported_frameworks_before_building(self):
        class EngineConsumerChecked(Exception):
            pass

        calls = []

        def run(command, *, cwd, env, check):
            self.assertTrue(check)
            if cwd.name == "PlayerConsumer":
                raise EngineConsumerChecked()
            command = list(map(str, command))
            calls.append(command)
            if command[:2] == ["dotnet", "restore"]:
                assets = cwd / "obj/project.assets.json"
                assets.parent.mkdir(exist_ok=True)
                assets.write_text(json.dumps({"libraries": {"Talewright/1.2.3": {}}}))

        with tempfile.TemporaryDirectory() as temporary, patch("verify_packages.subprocess.run", side_effect=run):
            with self.assertRaises(EngineConsumerChecked):
                smoke(Path(temporary), "1.2.3")

        default_builds = [i for i, command in enumerate(calls)
                          if command[:2] == ["dotnet", "build"] and not any(
                              argument.startswith("-p:TargetFramework=") for argument in command)]
        self.assertEqual(len(default_builds), 1)
        default_build = default_builds[0]
        self.assertIn("--no-restore", calls[default_build])
        default_restore = calls[default_build - 1]
        self.assertEqual(default_restore[:2], ["dotnet", "restore"])
        self.assertIn("--configfile", default_restore)
        self.assertIn("--no-http-cache", default_restore)

        for framework in ENGINE_FRAMEWORKS[:-1]:
            property_argument = f"-p:TargetFramework={framework}"
            builds = [i for i, command in enumerate(calls)
                      if command[:2] == ["dotnet", "build"] and property_argument in command]
            self.assertEqual(len(builds), 1)
            index = builds[0]
            self.assertIn("--no-restore", calls[index])
            restore = calls[index - 1]
            self.assertEqual(restore[:2], ["dotnet", "restore"])
            self.assertIn(property_argument, restore)
            self.assertIn("--configfile", restore)
            self.assertIn("--no-http-cache", restore)

    def write_package(self, directory, identity, version="1.2.3", dependency="1.2.3"):
        path = directory / f"{identity}.{version}.nupkg"
        dependencies = (f'<dependencies><group><dependency id="Talewright" version="{dependency}" />'
                        '</group></dependencies>') if identity.endswith(".Player") else ""
        if identity == "Talewright":
            groups = []
            for framework in ENGINE_FRAMEWORKS:
                groups.append(f'<group targetFramework="{framework}">'
                              '<dependency id="MessagePack" version="3.1.12" /></group>')
            dependencies = "<dependencies>" + "".join(groups) + "</dependencies>"
        with ZipFile(path, "w") as package:
            package.writestr(f"{identity}.nuspec", f"""<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
<metadata><id>{identity}</id><version>{version}</version><icon>icon.png</icon>{dependencies}</metadata></package>""")
            package.writestr("README.md", "Package readme")
            package.writestr("icon.png", "")
            if identity == "Talewright.LanguageServer":
                prefix = "tools/net11.0/any/"
                for name in ["Talewright.LanguageServer.dll", "Talewright.LanguageServer.deps.json",
                             "Talewright.LanguageServer.runtimeconfig.json", "Talewright.Authoring.dll",
                             *[f"{assembly}.dll" for assembly in ENGINE_ASSEMBLIES - {"Talewright.Runtime"}]]:
                    package.writestr(prefix + name, "")
                package.writestr(prefix + "DotnetToolSettings.xml",
                                 '<DotNetCliTool><Commands><Command Name="talewright-lsp" '
                                 'EntryPoint="Talewright.LanguageServer.dll" Runner="dotnet" /></Commands></DotNetCliTool>')
            elif identity == "Talewright.Cli":
                prefix = "tools/net11.0/any/"
                for name in ["Talewright.Cli.dll", "Talewright.Cli.deps.json",
                             "Talewright.Cli.runtimeconfig.json",
                             "Talewright.Debugger.dll",
                             "debug-assets/index.html",
                             "debug-assets/debugger.css",
                             "debug-assets/Talewright.Debugger.styles.css",
                             *MAP_ASSETS,
                             *PLAYER_ASSETS,
                             "publish-assets/launchers/start.sh",
                             "publish-assets/launchers/start.command",
                             "publish-assets/launchers/start.cmd",
                             "publish-assets/ENGINE-LICENSE.txt"]:
                    package.writestr(prefix + name, "")
                package.writestr(prefix + "DotnetToolSettings.xml",
                                 '<DotNetCliTool><Commands><Command Name="talewright" '
                                 'EntryPoint="Talewright.Cli.dll" Runner="dotnet" /></Commands></DotNetCliTool>')
                for assembly in ENGINE_ASSEMBLIES | {"Talewright.Player"}:
                    package.writestr(prefix + assembly + ".dll", "")
                for assembly in ("MessagePack", "MessagePack.Annotations", "Microsoft.NET.StringTools"):
                    package.writestr(prefix + assembly + ".dll", "")
                for rid in ["linux-x64", "linux-arm64", "win-x64", "win-arm64", "osx-x64", "osx-arm64"]:
                    extension = "dll" if rid.startswith("win") else "dylib" if rid.startswith("osx") else "so"
                    package.writestr(prefix + f"runtimes/{rid}/native/Photino.Native.{extension}", "")
            else:
                package.writestr(f"lib/net11.0/{identity}.dll", b"test placeholder")
            if identity == "Talewright":
                package.writestr("buildTransitive/Talewright.targets", "")
                for framework in ENGINE_FRAMEWORKS:
                    for assembly in ENGINE_ASSEMBLIES | {"Talewright"}:
                        for extension in ("dll", "xml"):
                            name = f"lib/{framework}/{assembly}.{extension}"
                            if name not in package.namelist():
                                package.writestr(name, b"test placeholder")
            if identity.endswith(".Player"):
                for name in ["staticwebassets/talewright.css",
                             "staticwebassets/Components/StoryPlayer.razor.js",
                             "staticwebassets/Saves/IndexedDbSaveStore.js",
                             "build/Talewright.Player.PackageAssets.json",
                             "build/Microsoft.AspNetCore.StaticWebAssets.targets",
                             "build/Talewright.Player.targets",
                             "buildMultiTargeting/Talewright.Player.targets",
                             "buildTransitive/Talewright.Player.targets"]:
                    package.writestr(name, "")
        return path

    def test_exactly_two_libraries_and_two_tools(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            self.write_package(directory, "Talewright")
            with self.assertRaises(ValueError):
                verify(directory, "1.2.3")
            self.write_package(directory, "Talewright.Player")
            with self.assertRaises(ValueError):
                verify(directory, "1.2.3")
            self.write_package(directory, "Talewright.Cli")
            with self.assertRaises(ValueError):
                verify(directory, "1.2.3")
            self.write_package(directory, "Talewright.LanguageServer")
            verify(directory, "1.2.3")
            self.write_package(directory, "Talewright.Host.Desktop")
            with self.assertRaises(ValueError):
                verify(directory, "1.2.3")

    def test_mismatched_package_or_dependency_versions_fail(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            self.write_package(directory, "Talewright")
            self.write_package(directory, "Talewright.Cli")
            player = self.write_package(directory, "Talewright.Player", dependency="1.0.0")
            with self.assertRaises(ValueError):
                verify(directory, "1.2.3")
            player.unlink()
            self.write_package(directory, "Talewright.Player", version="1.2.4")
            with self.assertRaises(ValueError):
                verify(directory, "1.2.3")

    def test_runtime_packages_reject_authoring_infrastructure(self):
        for identity in ["Talewright", "Talewright.Player"]:
            for dependency in [None, "Talewright.Authoring", "talewright.authoring", "TALEWRIGHT.AUTHORING",
                               "Talewright.LanguageServer", "talewright.languageserver"]:
                with self.subTest(identity=identity, dependency=dependency), tempfile.TemporaryDirectory() as temporary:
                    directory = Path(temporary)
                    for package_id in ["Talewright", "Talewright.Player", "Talewright.Cli"]:
                        self.write_package(directory, package_id)
                    path = directory / f"{identity}.1.2.3.nupkg"
                    with ZipFile(path) as package:
                        entries = {name: package.read(name) for name in package.namelist()}
                    if dependency is None:
                        entries["lib/net10.0/Talewright.Authoring.dll"] = b"tooling"
                    else:
                        spec = f"{identity}.nuspec"
                        entries[spec] = entries[spec].replace(b"</metadata>", (
                            f'<dependencies><dependency id="{dependency}" version="1.2.3" />'
                            '</dependencies></metadata>').encode())
                    with ZipFile(path, "w") as package:
                        for name, content in entries.items():
                            package.writestr(name, content)
                    with self.assertRaisesRegex(ValueError, "runtime package includes authoring infrastructure"):
                        verify(directory, "1.2.3")

    def test_missing_player_asset_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            self.write_package(directory, "Talewright")
            self.write_package(directory, "Talewright.Cli")
            player = self.write_package(directory, "Talewright.Player")
            with ZipFile(player) as package:
                entries = {name: package.read(name) for name in package.namelist()
                           if name != "staticwebassets/talewright.css"}
            with ZipFile(player, "w") as package:
                for name, content in entries.items():
                    package.writestr(name, content)
            with self.assertRaisesRegex(ValueError, "missing Razor asset"):
                verify(directory, "1.2.3")

    def test_language_server_requires_its_authoring_dependency(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            for identity in ["Talewright", "Talewright.Player", "Talewright.Cli", "Talewright.LanguageServer"]:
                self.write_package(directory, identity)
            server = directory / "Talewright.LanguageServer.1.2.3.nupkg"
            with ZipFile(server) as package:
                entries = {name: package.read(name) for name in package.namelist()
                           if name != "tools/net11.0/any/Talewright.Authoring.dll"}
            with ZipFile(server, "w") as package:
                for name, content in entries.items():
                    package.writestr(name, content)
            with self.assertRaisesRegex(ValueError, "missing tools/net11.0/any/Talewright.Authoring.dll"):
                verify(directory, "1.2.3")

    def test_missing_component_assembly_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            engine = self.write_package(directory, "Talewright")
            self.write_package(directory, "Talewright.Cli")
            self.write_package(directory, "Talewright.Player")
            with ZipFile(engine) as package:
                entries = {name: package.read(name) for name in package.namelist()
                           if name != "lib/net10.0/Talewright.Narrative.dll"}
            with ZipFile(engine, "w") as package:
                for name, content in entries.items():
                    package.writestr(name, content)
            with self.assertRaisesRegex(ValueError, "missing engine assembly asset"):
                verify(directory, "1.2.3")

    def test_supported_framework_requires_assemblies_and_dependency_group(self):
        for missing in ("lib/net10.0/Talewright.Runtime.dll", "group", "MessagePack"):
            with self.subTest(missing=missing), tempfile.TemporaryDirectory() as temporary:
                directory = Path(temporary)
                engine = self.write_package(directory, "Talewright")
                with ZipFile(engine) as package:
                    entries = {name: package.read(name) for name in package.namelist() if name != missing}
                if missing == "group":
                    spec = ET.fromstring(entries["Talewright.nuspec"])
                    groups = spec.find(".//{*}dependencies")
                    group = groups.find("{*}group[@targetFramework='net10.0']")
                    groups.remove(group)
                    entries["Talewright.nuspec"] = ET.tostring(spec)
                elif missing == "MessagePack":
                    spec = ET.fromstring(entries["Talewright.nuspec"])
                    for group in spec.findall(".//{*}group"):
                        for dependency in group.findall("{*}dependency[@id='MessagePack']"):
                            group.remove(dependency)
                    entries["Talewright.nuspec"] = ET.tostring(spec)
                with ZipFile(engine, "w") as package:
                    for name, content in entries.items():
                        package.writestr(name, content)
                with self.assertRaisesRegex(ValueError, "missing engine assembly asset|framework dependency groups|MessagePack"):
                    verify(directory, "1.2.3")

    def test_each_engine_framework_requires_messagepack(self):
        for framework in ENGINE_FRAMEWORKS:
            with self.subTest(framework=framework), tempfile.TemporaryDirectory() as temporary:
                directory = Path(temporary)
                engine = self.write_package(directory, "Talewright")
                with ZipFile(engine) as package:
                    entries = {name: package.read(name) for name in package.namelist()}
                spec = ET.fromstring(entries["Talewright.nuspec"])
                group = spec.find(f".//{{*}}group[@targetFramework='{framework}']")
                group.remove(group.find("{*}dependency[@id='MessagePack']"))
                entries["Talewright.nuspec"] = ET.tostring(spec)
                with ZipFile(engine, "w") as package:
                    for name, content in entries.items():
                        package.writestr(name, content)
                with self.assertRaisesRegex(ValueError, f"{framework} must declare the MessagePack"):
                    verify(directory, "1.2.3")

    def test_missing_debugger_asset_fails(self):
        prefix = "tools/net11.0/any/"
        required = ["Talewright.Debugger.dll", "debug-assets/index.html",
                    "debug-assets/debugger.css",
                    "debug-assets/Talewright.Debugger.styles.css",
                    *PLAYER_ASSETS,
                    *MAP_ASSETS]
        assets = len(required)
        for rid in ["linux-x64", "linux-arm64", "win-x64", "win-arm64", "osx-x64", "osx-arm64"]:
            extension = "dll" if rid.startswith("win") else "dylib" if rid.startswith("osx") else "so"
            required.append(f"runtimes/{rid}/native/Photino.Native.{extension}")
        for missing in required:
            with self.subTest(missing=missing), tempfile.TemporaryDirectory() as temporary:
                directory = Path(temporary)
                self.write_package(directory, "Talewright")
                self.write_package(directory, "Talewright.Player")
                tool = self.write_package(directory, "Talewright.Cli")
                with ZipFile(tool) as package:
                    entries = {name: package.read(name) for name in package.namelist()
                               if name != prefix + missing}
                with ZipFile(tool, "w") as package:
                    for name, content in entries.items():
                        package.writestr(name, content)
                with self.assertRaises(ValueError) as failure:
                    verify(directory, "1.2.3")
                self.assertIn("missing", str(failure.exception))
                self.assertIn(missing if missing in required[:assets] else missing.split("/")[1],
                              str(failure.exception))

    def test_missing_tool_entry_point_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            self.write_package(directory, "Talewright")
            self.write_package(directory, "Talewright.Player")
            tool = self.write_package(directory, "Talewright.Cli")
            with ZipFile(tool) as package:
                entries = {name: package.read(name) for name in package.namelist()
                           if not name.endswith("DotnetToolSettings.xml")}
            with ZipFile(tool, "w") as package:
                for name, content in entries.items():
                    package.writestr(name, content)
            with self.assertRaisesRegex(ValueError, "missing tools/"):
                verify(directory, "1.2.3")

    def test_missing_cli_launcher_asset_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            self.write_package(directory, "Talewright")
            self.write_package(directory, "Talewright.Player")
            tool = self.write_package(directory, "Talewright.Cli")
            with ZipFile(tool) as package:
                entries = {name: package.read(name) for name in package.namelist()
                           if not name.endswith("publish-assets/launchers/start.sh")}
            with ZipFile(tool, "w") as package:
                for name, content in entries.items():
                    package.writestr(name, content)
            with self.assertRaisesRegex(ValueError, "missing .*publish-assets/launchers/start.sh"):
                verify(directory, "1.2.3")

    def test_missing_cli_engine_license_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            self.write_package(directory, "Talewright")
            self.write_package(directory, "Talewright.Player")
            tool = self.write_package(directory, "Talewright.Cli")
            with ZipFile(tool) as package:
                entries = {name: package.read(name) for name in package.namelist()
                           if not name.endswith("publish-assets/ENGINE-LICENSE.txt")}
            with ZipFile(tool, "w") as package:
                for name, content in entries.items():
                    package.writestr(name, content)
            with self.assertRaisesRegex(ValueError, "missing .*publish-assets/ENGINE-LICENSE.txt"):
                verify(directory, "1.2.3")


class DesktopArchiveTests(unittest.TestCase):
    def write_archive(self, path, *, missing=None, executable=True, self_contained=True):
        files = {name: "" for name in ["start.sh", "start.command", "start.cmd",
                                       "Story Name.sh", "Story Name.command", "Story Name.cmd",
                                       "ENGINE-LICENSE.txt", "DEPLOYMENT.txt",
                                       "story.storypack"]}
        for os_name, native, runtime in [("linux", "Photino.Native.so", "libcoreclr.so"),
                                        ("win", "Photino.Native.dll", "coreclr.dll"),
                                        ("osx", "Photino.Native.dylib", "libcoreclr.dylib")]:
            for cpu in ["x64", "arm64"]:
                prefix = f"internal/{os_name}-{cpu}/"
                for name in ["Talewright.Host.Desktop" + (".exe" if os_name == "win" else ""),
                             "Talewright.Host.Desktop.dll", native, runtime, "THIRD-PARTY-NOTICES.txt",
                             "wwwroot/index.html",
                             "wwwroot/_content/Talewright.Player/talewright.css",
                             "wwwroot/_content/Talewright.Player/Components/StoryPlayer.razor.js",
                             "wwwroot/_content/Talewright.Player/Saves/IndexedDbSaveStore.js"]:
                    files[prefix + name] = ""
                if os_name == "win":
                    files[prefix + "WebView2Loader.dll"] = ""
                    files[prefix + "nfd.dll"] = ""
                elif os_name == "osx":
                    files[prefix + "libnfd.dylib"] = ""
                framework = {"name": "Microsoft.NETCore.App", "version": "10.0.13"}
                options = {"includedFrameworks": [framework]} if self_contained else {"framework": framework}
                files[prefix + "Talewright.Host.Desktop.runtimeconfig.json"] = json.dumps({"runtimeOptions": options})
        with ZipFile(path, "w") as archive:
            for name, content in files.items():
                if name != missing:
                    entry = ZipInfo("Story Name/" + name)
                    entry.external_attr = (0o100755 if executable else 0o100644) << 16
                    archive.writestr(entry, content)

    def test_requires_all_six_self_contained_builds_and_executable_launchers(self):
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "desktop.zip"
            self.write_archive(path)
            self.assertEqual("Story Name/", verify_desktop_archive(path))
            for change, error in [
                    ({"missing": "internal/win-arm64/coreclr.dll"}, "missing"),
                    ({"missing": "internal/win-x64/nfd.dll"}, "missing"),
                    ({"missing": "internal/osx-arm64/libnfd.dylib"}, "missing"),
                    ({"missing": "internal/linux-x64/THIRD-PARTY-NOTICES.txt"}, "missing"),
                    ({"self_contained": False}, "installed .NET"),
                    ({"executable": False}, "executable permissions")]:
                with self.subTest(change=change):
                    self.write_archive(path, **change)
                    with self.assertRaisesRegex(ValueError, error):
                        verify_desktop_archive(path)

    def test_rejects_files_outside_game_folder(self):
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "desktop.zip"
            for name in ["loose.txt", "Another Game/loose.txt"]:
                with self.subTest(name=name):
                    self.write_archive(path)
                    with ZipFile(path, "a") as archive:
                        archive.writestr(name, "")
                    with self.assertRaisesRegex(ValueError, "one game folder"):
                        verify_desktop_archive(path)


class UiTestImageContracts(unittest.TestCase):
    ROOT = Path(__file__).resolve().parents[1]

    def test_image_metadata_matches_repository_version_pins(self):
        metadata = json.loads((self.ROOT / ".github/docker/ui-tests/image.json").read_text())
        e2e = ET.parse(self.ROOT / "player/tests/Talewright.Player.E2E.Tests/Talewright.Player.E2E.Tests.csproj")
        playwright = [package.attrib["Version"] for package in e2e.findall(".//PackageReference")
                      if package.attrib["Include"] == "Microsoft.Playwright"]
        self.assertEqual(playwright, [metadata["playwright"]])
        global_json = json.loads((self.ROOT / "global.json").read_text())
        self.assertIn(global_json["sdk"]["version"],
                      [metadata["sdk_request"], *metadata.get("additional_sdk_requests", [])])
        self.assertIn("11.0.100", metadata["additional_sdk_requests"])
        self.assertRegex(metadata["reference"], r"^ghcr\.io/squid-farm/talewright-ui-tests:pw\d+\.\d+\.\d+-r\d+$")
        self.assertEqual(metadata["node_major"], 22)

    def test_image_verifier_accepts_only_declared_sdk_requests(self):
        verifier = runpy.run_path(str(self.ROOT / ".github/docker/ui-tests/verify.py"))["verify_versions"]
        metadata = {"playwright": "1.63.0", "sdk_request": "10.0.100",
                    "additional_sdk_requests": ["11.0.100"]}
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            project = root / "player/tests/Talewright.Player.E2E.Tests"
            project.mkdir(parents=True)
            (project / "Talewright.Player.E2E.Tests.csproj").write_text(
                '<Project><ItemGroup><PackageReference Include="Microsoft.Playwright" '
                'Version="1.63.0" /></ItemGroup></Project>')
            for version in ("10.0.100", "11.0.100"):
                with self.subTest(version=version):
                    (root / "global.json").write_text(json.dumps({"sdk": {"version": version}}))
                    verifier(root, metadata)
            (root / "global.json").write_text(json.dumps({"sdk": {"version": "10.0.100"}}))
            verifier(root, {"playwright": "1.63.0", "sdk_request": "10.0.100"})
            (root / "global.json").write_text(json.dumps({"sdk": {"version": "9.0.100"}}))
            with self.assertRaisesRegex(ValueError, "not in image contract"):
                verifier(root, metadata)

    def test_publish_plan_only_publishes_unpublished_tags_from_main(self):
        plan = ui_test_image_plan
        reference = "ghcr.io/squid-farm/talewright-ui-tests:pw1.63.0-r2"
        main = "refs/heads/main"
        cases = [
            ("push", main, True, False, True, True),
            ("push", main, False, True, False, False),
            ("workflow_dispatch", main, True, False, True, True),
            ("workflow_dispatch", main, True, True, False, False),
            ("workflow_dispatch", "refs/heads/topic", True, False, True, False),
            ("pull_request", "refs/pull/1/merge", True, False, True, False),
            ("pull_request", "refs/pull/1/merge", False, True, False, False),
        ]
        for event, ref, changed, exists, build, publish in cases:
            with self.subTest(event=event, ref=ref, changed=changed, exists=exists):
                result = plan.decide(event, ref, changed, exists, reference)
                self.assertEqual((result["build"], result["publish"]), (build, publish))
        for event in ("push", "pull_request"):
            with self.subTest(event=event, stale_tag=True):
                with self.assertRaisesRegex(SystemExit, "Bump the revision"):
                    plan.decide(event, main, True, True, reference)

    def test_publish_plan_detects_image_definition_changes(self):
        plan = ui_test_image_plan
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            git = lambda *args: subprocess.run(["git", *args], cwd=root, check=True,
                                               capture_output=True, text=True).stdout.strip()
            git("init", "-q")
            git("config", "user.email", "ci@example.com")
            git("config", "user.name", "CI")
            context = root / plan.CONTEXT
            context.mkdir(parents=True)
            (context / "Dockerfile").write_text("FROM scratch\n")
            (root / "README.md").write_text("one\n")
            git("add", ".")
            git("commit", "-qm", "base")
            base = git("rev-parse", "HEAD")
            (root / "README.md").write_text("two\n")
            git("commit", "-qam", "docs")
            docs = git("rev-parse", "HEAD")
            (context / "Dockerfile").write_text("FROM scratch\nENV X=1\n")
            git("commit", "-qam", "image")
            image = git("rev-parse", "HEAD")

            self.assertFalse(plan.context_changed(base, docs, root))
            self.assertTrue(plan.context_changed(docs, image, root))
            self.assertTrue(plan.context_changed(plan.ZERO_SHA, image, root))


if __name__ == "__main__":
    unittest.main()

#!/usr/bin/python3
"""Native actions and accessibility observations; test cases and assertions live in C#/xUnit."""

import argparse
from contextlib import contextmanager
import json
from pathlib import Path
import re
import signal
import subprocess
import sys
import time
import traceback

import gi

gi.require_version("Gdk", "3.0")
gi.require_version("GdkPixbuf", "2.0")
gi.require_version("GdkX11", "3.0")
from gi.repository import Gdk, GdkPixbuf, GdkX11, GLib
import pyatspi


def normalized(value):
    return " ".join(value.split())


def normalized_lines(value):
    return "\n".join(normalized(line) for line in value.splitlines()).strip()


def nodes(root):
    stack = [(root, 0)]
    while stack:
        node, depth = stack.pop()
        if depth > 40 or node.getState().contains(pyatspi.STATE_DEFUNCT):
            continue
        yield node
        count = node.childCount
        if count >= 0:
            stack.extend((child, depth + 1) for child in
                         (node.getChildAtIndex(index) for index in reversed(range(count))) if child is not None)


def descendants(parent):
    rows = subprocess.check_output(["ps", "-eo", "pid=,ppid="], text=True).splitlines()
    children = {}
    for row in rows:
        pid, ppid = map(int, row.split())
        children.setdefault(ppid, []).append(pid)
    found = set()
    pending = [parent]
    while pending:
        for pid in children.get(pending.pop(), []):
            found.add(pid)
            pending.append(pid)
    return found


def running(pid):
    try:
        status = Path(f"/proc/{pid}/stat").read_text()
    except FileNotFoundError:
        return False
    return status.rsplit(")", 1)[1].strip().split()[0] != "Z"


class Desktop:
    def __init__(self, executable, output, paths, child_window):
        self.output = output
        self.child_window = child_window
        output.mkdir(parents=True, exist_ok=True)
        self.log = (output / "app.log").open("w")
        command = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]
        self.process = subprocess.Popen(
            [*command, *paths], cwd=executable.parent,
            stdout=self.log, stderr=subprocess.STDOUT,
        )

    def root(self):
        desktop = pyatspi.Registry.getDesktop(0)
        pids = descendants(self.process.pid) if self.child_window else {self.process.pid}
        for application in desktop:
            if application and application.get_process_id() in pids:
                return application
        return None

    def wait(self, predicate, description):
        deadline = time.monotonic() + 15
        last_error = None
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                raise RuntimeError(f"Photino exited with {self.process.returncode}: {self.output / 'app.log'}")
            try:
                result = predicate()
                if result:
                    return result
            except GLib.Error as error:
                last_error = error
            time.sleep(0.1)
        raise TimeoutError(f"Native action timed out: {description}; last accessibility error: {last_error}")

    def busy_regions(self):
        # WebKitGTK maps aria-busy="true" to STATE_BUSY and does not expose hidden regions.
        root = self.root()
        if root is None:
            return None
        return [normalized(node.name) or node.getRoleName() for node in nodes(root)
                if node.getState().contains(pyatspi.STATE_BUSY)]

    def when_ready(self, predicate, description):
        """Every action and observation waits for the player's readiness contract before touching the app."""
        def ready():
            busy = self.busy_regions()
            if busy is not None and not busy:
                return predicate()

        try:
            return self.wait(ready, description)
        except TimeoutError as error:
            busy = self.busy_regions()
            if busy is None:
                raise TimeoutError(f"Native action timed out: {description}; "
                                   "the player's AT-SPI root is unavailable") from error
            if not busy:
                raise
            raise TimeoutError(f"Native action timed out: {description}; "
                               f"the player stayed busy: {', '.join(busy)}") from error

    def find(self, name=None, role=None, pattern=None, within=None):
        root = self.root()
        if root is None:
            return None
        if within is not None:
            root = next((node for node in nodes(root) if normalized(node.name) == within), None)
            if root is None:
                return None
        return next((node for node in nodes(root)
                     if (name is None or normalized(node.name) == name)
                     and (role is None or node.getRoleName() == role)
                     and (pattern is None or re.fullmatch(pattern, normalized(node.name)))), None)

    def click(self, **query):
        def enabled():
            node = self.find(**query)
            if node is None:
                return None
            state = node.getState()
            return node if (state.contains(pyatspi.STATE_ENABLED)
                            and state.contains(pyatspi.STATE_SENSITIVE)) else None

        node = self.when_ready(enabled, f"enabled activation target {query}")
        actions = node.queryAction()
        if actions.nActions == 0 or not actions.doAction(0):
            raise RuntimeError(f"Control does not support activation: {query}")

    def click_at(self, x, y):
        self.activate_window()
        self.when_ready(lambda: True, f"click at ({x}, {y})")
        pyatspi.Registry.generateMouseEvent(x, y, "b1c")

    def drag(self, from_x, from_y, to_x, to_y):
        self.activate_window()
        pyatspi.Registry.generateMouseEvent(from_x, from_y, "b1p")
        try:
            time.sleep(0.05)
            pyatspi.Registry.generateMouseEvent(to_x, to_y, "abs")
            time.sleep(0.05)
        finally:
            pyatspi.Registry.generateMouseEvent(to_x, to_y, "b1r")

    def scroll_at(self, x, y, direction):
        if direction not in (-1, 1):
            raise ValueError(f"Scroll direction must be -1 or 1, got {direction}")
        self.activate_window()
        pyatspi.Registry.generateMouseEvent(x, y, "b4c" if direction > 0 else "b5c")

    def key(self, key, event=pyatspi.KEY_PRESSRELEASE):
        key = {"Enter": "Return", "Space": "space"}.get(key, key)
        found, entries = Gdk.Keymap.get_for_display(Gdk.Display.get_default()).get_entries_for_keyval(
            Gdk.keyval_from_name(key))
        if not found:
            raise RuntimeError(f"No hardware keycode for {key}")
        pyatspi.Registry.generateKeyboardEvent(entries[0].keycode, None, event)

    def window_id(self):
        root = self.root()
        if root is None:
            raise RuntimeError("No accessible application owns the Photino window")
        pid = root.get_process_id()
        windows = subprocess.check_output(["wmctrl", "-lp"], text=True).splitlines()
        window = next((line.split()[0] for line in windows
                       if len(line.split()) >= 3 and line.split()[2] == str(pid)), None)
        if window is None:
            raise RuntimeError("No window belongs to the Photino process")
        return window

    def resize(self, width, height):
        window_id = self.window_id()
        subprocess.run(["wmctrl", "-ir", window_id, "-e", f"0,-1,-1,{width},{height}"], check=True)
        window = GdkX11.X11Window.foreign_new_for_display(Gdk.Display.get_default(), int(window_id, 16))
        self.wait(lambda: tuple(window.get_geometry())[2:] == (width, height),
                  f"native window reaches {width}x{height}")

        # wmctrl returns before WebKit reflows, so wait until consecutive accessible geometry reads agree.
        def geometry():
            root = self.root()
            if root is None:
                return None
            extents = []
            for node in nodes(root):
                try:
                    extents.append(tuple(node.queryComponent().getExtents(pyatspi.DESKTOP_COORDS)))
                except NotImplementedError:
                    pass
            return extents
        previous = None

        def settled():
            nonlocal previous
            current, previous = previous, geometry()
            return current is not None and current == previous
        self.wait(settled, f"native layout settles at {width}x{height}")

    def window_active(self):
        frame = self.find(role="frame")
        return frame is not None and frame.getState().contains(pyatspi.STATE_ACTIVE)

    def activate_window(self):
        subprocess.run(["wmctrl", "-ia", self.window_id()], check=True)
        self.wait(self.window_active, "native player window becomes active")

    def cancel(self, signum):
        if not self.child_window:
            raise RuntimeError("Cancellation verification requires a child-window launcher")
        child_pids = descendants(self.process.pid)
        root = self.root()
        if root is None or root.get_process_id() not in child_pids:
            raise RuntimeError("No native player child was found before cancellation")
        self.process.send_signal(signum)
        result = self.process.wait(timeout=20)
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and any(running(pid) for pid in child_pids):
            time.sleep(0.1)
        remaining = [pid for pid in child_pids if running(pid)]
        if remaining:
            raise RuntimeError(f"Native player processes survived cancellation: {remaining}")
        return result

    def upload(self, path, control_name="Story archive"):
        Path(path).resolve(strict=True)
        self.click(name=control_name, role="push button")
        self.wait(lambda: self.find(role="file chooser"), "file chooser")
        self.key("Control_L", pyatspi.KEY_PRESS)
        try:
            self.key("l")
        finally:
            self.key("Control_L", pyatspi.KEY_RELEASE)

        def location():
            root = self.root()
            return None if root is None else next((node for node in nodes(root)
                if node.getRoleName() == "text"
                and node.getState().contains(pyatspi.STATE_EDITABLE)
                and node.getState().contains(pyatspi.STATE_FOCUSED)), None)
        entry = self.wait(location, "editable file chooser location")
        entry.queryEditableText().setTextContents(path)
        actions = entry.queryAction()
        activate = next((index for index in range(actions.nActions)
                         if actions.getName(index) == "activate"), None)
        if activate is None or not actions.doAction(activate):
            raise RuntimeError("The GTK location entry does not support activation")
        self.wait(lambda: self.find(role="file chooser") is None, "file chooser accepts selected archive")

    def snapshot(self):
        root = self.root()
        if root is None:
            return {"name": "", "role": "", "text": "", "focused": False, "enabled": False, "pressed": False,
                    "bounds": {"x": 0, "y": 0, "width": 0, "height": 0}, "children": []}

        def serialize(node, depth=0):
            if depth > 40 or node.getState().contains(pyatspi.STATE_DEFUNCT):
                return None
            content = ""
            try:
                content = node.queryText().getText(0, -1)
            except NotImplementedError:
                pass
            bounds = {"x": 0, "y": 0, "width": 0, "height": 0}
            try:
                rectangle = node.queryComponent().getExtents(pyatspi.DESKTOP_COORDS)
                bounds = dict(zip(bounds, rectangle))
            except NotImplementedError:
                pass
            count = node.childCount
            children = []
            for index in range(max(0, count)):
                child = node.getChildAtIndex(index)
                if child is not None:
                    data = serialize(child, depth + 1)
                    if data is not None:
                        children.append(data)
            state = node.getState()
            return {"name": normalized(node.name), "role": node.getRoleName(), "text": normalized_lines(content),
                    "focused": state.contains(pyatspi.STATE_FOCUSED),
                    "enabled": state.contains(pyatspi.STATE_ENABLED) and state.contains(pyatspi.STATE_SENSITIVE),
                    "pressed": state.contains(pyatspi.STATE_PRESSED),
                    "bounds": bounds, "children": children}
        return serialize(root)

    def close(self):
        try:
            (self.output / "accessibility.json").write_text(json.dumps(self.snapshot(), indent=2))
            window = Gdk.get_default_root_window()
            screenshot = Gdk.pixbuf_get_from_window(window, 0, 0, window.get_width(), window.get_height())
            if screenshot is None:
                raise RuntimeError("Could not capture native display")
            screenshot.savev(str(self.output / "screen.png"), "png", [], [])
        finally:
            if self.process.poll() is None:
                self.process.terminate()
                try:
                    self.process.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    self.process.kill()
                    self.process.wait(timeout=8)
            self.log.close()


def serve(args):
    app = None
    try:
        for line in sys.stdin:
            try:
                request = json.loads(line)
                command = request["command"]
                arguments = request.get("arguments") or {}
                result = None
                if command == "launch":
                    if app is not None:
                        raise RuntimeError("An app is already running")
                    app = Desktop(args.executable.resolve(strict=True), args.output, arguments["paths"],
                                  args.child_window)
                elif app is None:
                    raise RuntimeError("Launch the app first")
                elif command == "snapshot":
                    if arguments.get("ready"):
                        result = app.when_ready(app.snapshot, "observe the player")
                    else:
                        result = app.wait(app.snapshot, "read accessibility tree")
                elif command == "image-pixel":
                    image = GdkPixbuf.Pixbuf.new_from_file(arguments["path"])
                    x, y = arguments["x"], arguments["y"]
                    if not 0 <= x < image.get_width() or not 0 <= y < image.get_height():
                        raise ValueError("Pixel coordinates are outside the image")
                    offset = y * image.get_rowstride() + x * image.get_n_channels()
                    result = list(image.get_pixels()[offset:offset + 3])
                elif command == "screen-pixel":
                    window = Gdk.get_default_root_window()
                    image = Gdk.pixbuf_get_from_window(window, arguments["x"], arguments["y"], 1, 1)
                    if image is None:
                        raise RuntimeError("Could not capture native display pixel")
                    result = list(image.get_pixels()[:3])
                elif command == "click":
                    app.click(**arguments)
                elif command == "click-at":
                    app.click_at(arguments["x"], arguments["y"])
                elif command == "drag":
                    app.drag(**arguments)
                elif command == "scroll-at":
                    app.scroll_at(**arguments)
                elif command == "activate":
                    app.when_ready(lambda: app.find(name=arguments["name"]), "keyboard activation target")
                    app.activate_window()
                    node = app.wait(lambda: app.find(name=arguments["name"]), "keyboard activation target")
                    if not node.queryComponent().grabFocus():
                        raise RuntimeError(f"Could not focus keyboard activation target: {arguments['name']}")
                    app.wait(lambda: (target := app.find(name=arguments["name"])) is not None
                             and target.getState().contains(pyatspi.STATE_FOCUSED) and app.window_active(),
                             f"keyboard activation target and window receive focus: {arguments['name']}")
                    app.key("Space")
                elif command == "activate-window":
                    app.activate_window()
                elif command == "scroll":
                    node = app.wait(lambda: app.find(**arguments), "scroll accessibility target into view")
                    if not node.queryComponent().scrollTo(pyatspi.SCROLL_ANYWHERE):
                        raise RuntimeError(f"Could not scroll target into view: {arguments}")
                elif command == "fill":
                    node = app.when_ready(lambda: app.find(name=arguments["name"]), "editable named field")
                    node.queryComponent().grabFocus()
                    app.key("Control_L", pyatspi.KEY_PRESS)
                    try:
                        app.key("a")
                    finally:
                        app.key("Control_L", pyatspi.KEY_RELEASE)
                    pyatspi.Registry.generateKeyboardEvent(0, arguments["value"], pyatspi.KEY_STRING)
                    app.wait(lambda: node.queryText().getText(0, -1) == arguments["value"],
                             "finish typing the named field")
                    app.key("Tab")
                elif command == "upload":
                    app.upload(**arguments)
                elif command == "key":
                    app.when_ready(lambda: True, f"press {arguments['key']}")
                    app.key(**arguments)
                elif command == "resize":
                    app.resize(arguments["width"], arguments["height"])
                elif command == "close-window":
                    subprocess.run(["wmctrl", "-ic", app.window_id()], check=True)
                    result = app.process.wait(timeout=20)
                elif command == "cancel":
                    result = app.cancel({"interrupt": signal.SIGINT, "terminate": signal.SIGTERM}[arguments["signal"]])
                elif command == "close":
                    try:
                        app.close()
                    finally:
                        app = None
                else:
                    raise ValueError(f"Unknown command: {command}")
                print(json.dumps({"ok": True, "result": result}), flush=True)
                if command == "close":
                    return 0
            except Exception:
                # The RPC boundary reports the full failure to the C# runner, never a success-shaped default.
                print(json.dumps({"ok": False, "error": traceback.format_exc()}), flush=True)
                return 1
    finally:
        if app is not None:
            app.close()
    return 0


@contextmanager
def window_manager(output):
    output.mkdir(parents=True, exist_ok=True)
    with (output / "window-manager.log").open("w") as log:
        manager = subprocess.Popen(["xfwm4", "--compositor=off", "--sm-client-disable"],
                                   stdout=log, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 10
            while True:
                if manager.poll() is not None:
                    raise RuntimeError(f"Window manager exited: {output / 'window-manager.log'}")
                status = subprocess.run(["wmctrl", "-m"], capture_output=True, text=True, check=False)
                if status.returncode == 0 and "Xfwm4" in status.stdout:
                    break
                if time.monotonic() >= deadline:
                    raise TimeoutError("Private Xfwm4 window manager did not become ready")
                time.sleep(0.1)
            yield
        finally:
            if manager.poll() is None:
                manager.terminate()
                try:
                    manager.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    manager.kill()
                    manager.wait(timeout=5)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    subcommands = parser.add_subparsers(dest="mode", required=True)
    adapter = subcommands.add_parser("adapter")
    adapter.add_argument("--executable", type=Path, required=True)
    adapter.add_argument("--output", type=Path, required=True)
    adapter.add_argument("--child-window", action="store_true")
    session = subcommands.add_parser("session")
    session.add_argument("--output", type=Path, required=True)
    session.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if args.mode == "adapter":
        return serve(args)
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    if not command:
        parser.error("session requires a command after --")
    with window_manager(args.output):
        return subprocess.run(command, check=False).returncode


if __name__ == "__main__":
    sys.exit(main())

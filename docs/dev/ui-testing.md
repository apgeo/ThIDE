# UI testing and automation

ThIDE has two complementary ways to drive the real, running app, for unattended test runs as well
as for interactive use by a developer or a coding agent.

| | In-app automation server | AT-SPI driver (`uidrive`) |
|---|---|---|
| Talks to | Avalonia's automation-peer tree, from inside the process | the Linux accessibility bus, from outside |
| Protocol | MCP over loopback HTTP (`ui_*` tools) | Python library + CLI |
| Platforms | Windows, Linux, macOS | Linux |
| Input | invoke/toggle/select/expand patterns, routed key and text events | AT-SPI actions, real X11 mouse and keyboard (xdotool) |
| Can read | everything the tree has, plus the code editor's text and any property path (`DataContext.Status`) | names, states, bounds, text of text boxes |
| Screenshots | rendered by the app (no display needed; native web views come out blank) | real screen capture (includes the 3D web view) |
| Tests | `tests/ThIDE.UiTests` (C#, xUnit) | `tests/e2e-linux` (pytest) |

Both use the same selector language and the same invented fixture project (`tests/ui-fixtures/`).

## Running the tests

```sh
tests/run-ui-tests.sh            # both suites
tests/run-ui-tests.sh mcp        # C# suite only
tests/run-ui-tests.sh atspi      # AT-SPI suite only (Linux)
tests/run-ui-tests.sh atspi -k 3d -x   # extra args go to pytest / dotnet test
tests/run-ui-tests.sh quarantine # only the quarantined C# tests
UI_RETRY=1 tests/run-ui-tests.sh mcp   # re-run failed C# tests once, as CI does
```

On Linux the script runs everything on a private Xvfb display with its own D-Bus session and a
throw-away profile, so it needs no desktop and never touches your settings. Results, including a
screenshot, the element tree and the app log for every failed AT-SPI test, go to `tests/ui-artifacts/`.

`dotnet test ThIDE.sln` stays a unit-test run: the UI tests skip themselves unless `THIDE_UI_TESTS=1`.

**On CI** the C# suite is blocking and the AT-SPI suite is not:

- A C# test that fails is re-run once by name (`UI_RETRY=1`). If it passes the second time, the run
  shows a "Flaky UI test" warning and stays green; a test that fails twice fails the build.
- A C# test that is known to be unstable gets `[Trait("Category", "Quarantine")]`. The blocking run
  leaves it out; a separate step runs the quarantined tests and only warns. Quarantine is a
  holding pen, not a skip list: fix the test and drop the trait.
- The AT-SPI suite depends on the desktop accessibility stack, which is not stable on hosted
  runners. A failure shows as a warning and in the run summary, with the artifacts attached.

Linux prerequisites (Ubuntu): `xvfb xfwm4 at-spi2-core xdotool python3-gi gir1.2-atspi-2.0
python3-pil python3-pytest libwebkit2gtk-4.1-0`. Install `therion` and `survex` too for the compile
and 3D tests (they skip without Therion).

## Selectors

| Selector | Matches |
|---|---|
| `#Toolbar.OpenFile` | automation id (`AutomationProperties.AutomationId`, else `x:Name`) |
| `name:3D Viewer` or `3D Viewer` | exact accessible name |
| `name~:^Open` / `text~:demo\.lox` | regex on name / on text content |
| `role:TabItem` | automation control type (`role:page tab` in AT-SPI terms) |
| `type:TextEditor` | control class (in-app server only) |
| `state:selected` | selected, focused, checked, expanded, enabled, showing (in-app server; uidrive has `--state`) |
| `a;b` | both terms |
| `#Viewer3D.View >> role:Text` | a descendant |
| `...@2` | the third match |

Automation ids follow `<Area>.<Thing>`: `Menu.File`, `Menu.Build.Build`, `Toolbar.Compile`,
`Welcome.OpenWorkspaceFolder`, `Viewer3D.ResetView`, `Diagnostics.Filter`,
`WorkspaceExplorer.Tree`, `Preferences.Ok`. New interactive controls should get one, and icon-only
controls also need a localized `AutomationProperties.Name` (usually the tooltip's key).

Tools that act on an element wait up to 5 s for it to appear, so a call right after a click doesn't
race the UI.

## Local history scenario

`LocalHistoryUiTests` works in a folder without git: it turns local history on
(`#LocalHistory.TurnOn`; off by default), then a save, the timeline (`#LocalHistory.Window`, rows
as `role:ListItem;name~:Before a save`), Compare, Restore, a file deleted outside ThIDE and brought back
(`#MissingFiles.BringBack`), and Delete in Preferences (`#Preferences.LocalHistory.*`). The versions land in
the throw-away profile.

## Git scenarios

`GitHistoryUiTests` and `GitPolishUiTests` build throw-away repositories from the invented fixture
(identity set in the repository, never globally) and drive the git features end to end: the diff
editor, History and its graph (`#History.Branches`, `#History.Filter.*`; a row's name says what the graph
shows), blame, the check before a commit and its **Go to** (`#Git.Commit.CheckItem.GoTo`), the
Git log naming each operation (`#GitLog.Row.Operation`), the coordinates guard before a push
(`#Git.Guard.*`), What changed from a commit (`#History.WhatChanged`, `#ChangeReport.*`) and
**Combine additions** on a conflict (`#SourceControl.Conflict.Combine`). Git is allowed in the folder
first through `#StatusBar.Git` and `#Confirm.Ok`.

`PastBuildUiTests` builds an old version of the project (`#History.BuildAsItWas`, `#PastBuild.*`) with
`tests/StubTherion`, a small program named `therion` that writes the outputs a thconfig asks for and a
log. The profile names it in `external-tools.json`, because an installed Therion is found before PATH.
`THIDE_UI_TEST_THERION` (a path) runs the scenario with a real Therion instead, and
`THIDE_TEST_THERION` does the same for the real-Therion test in `ThIDE.Tests`.

A test that needs more in the throw-away profile than settings writes it with
`ThideApp.StartWithProfileAsync` (file name → content in the profile's ThIDE folder). The push guard
test uses it to record its local bare remote as public in `git-remotes.json`, so no network check runs.

## Driving the app by hand or from an agent

```sh
U="python3 tools/uidrive/uidrive.py"
$U start --automation --project tests/ui-fixtures/demo-cave/demo.thconfig
$U tree                                   # what's on screen (compact; --hidden / --raw for more)
$U click "role:page tab;name:3D Viewer"   # AT-SPI action; --mouse for a real click
$U type "# hello" --into "#Editor"        # real keyboard
$U shot --of "#Viewer3D.View"             # PNG path is printed
$U call ui_get '{"selector": "type:TextEditor"}'           # in-app server: full editor text
$U call ui_menu '{"path": "Build > Build"}'
$U call ui_screenshot '{"selector": "#Toolbar.Panel"}' --png toolbar.png
$U log                                    # app stdout/stderr
$U stop
```

### Isolation and fresh starts

Each session runs the app, the window manager and the session bus inside a throw-away profile
(`<runtime>/thide-uidrive/<session>/profile`, normally under `/run/user/<uid>`). `HOME` and the four
XDG base directories (`XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `XDG_CACHE_HOME`, `XDG_STATE_HOME`) point into
it, so ThIDE's settings, GTK's `recently-used.xbel` and `gtk-3.0/bookmarks`, and the folders a file
chooser lists (Desktop, Documents) all come from the profile and never from your own home. `HOME` is
redirected because GTK falls back to `~/.gtk-bookmarks` and `~/.recently-used.xbel`, and the bus daemon
gets the same environment because the portal that shows GTK file choosers is started by the bus and
inherits the daemon's environment, not the app's. `tests/e2e-linux/test_profile_isolation.py` checks
this by asking GLib and GTK which paths they would use under that environment (it never opens a file of
your real home).

A session name keeps its profile across `stop`/`start`: tabs, recent files and the "unclean shutdown"
flag of the earlier run come back. Pass `start --fresh` to wipe the session's own profile first (it is
refused together with `--profile`, which names a folder you own), or use a new session name. Delete
`<runtime>/thide-uidrive/<session>` when you are done with a session that touched private data.

The session (display, bus, profile, app) survives the CLI exiting, so an agent can issue one
command per step and reconnect after a disconnect. Use `--session NAME` to run several side by side.

To give an MCP-capable agent the `ui_*` tools natively, start with `--automation` (the `default`
session listens on port 47800) and register the server, e.g. copy `tools/uidrive/mcp.example.json`
into your local MCP config. Its `headersHelper` reads the bearer token of the running session.

## The in-app server

`ThIDE/Services/UiAutomation/`. It starts only when the process is launched with
`THIDE_UI_AUTOMATION=1`, binds to 127.0.0.1, requires a bearer token, and writes its endpoint
(`port`, `token`, `url`) to `THIDE_UI_AUTOMATION_ENDPOINT` (default
`<app data>/ThIDE/ui-automation-endpoint.json`, owner-only). `THIDE_UI_AUTOMATION_PORT` and
`THIDE_UI_AUTOMATION_TOKEN` pin the port and token. It is separate from the user-facing project MCP
server and is never enabled by a setting.

Tools: `ui_windows`, `ui_tree`, `ui_find`, `ui_get`, `ui_invoke`, `ui_menu`, `ui_set_text`, `ui_key`,
`ui_type`, `ui_wait`, `ui_screenshot`.

## Known limits

- Avalonia's MenuItem peers have no invoke/expand pattern; the server drives `MenuItem` directly and
  `uidrive click` falls back to a real mouse click. After it runs an item, `ui_menu` closes the menu as a
  click would, so a screenshot taken next shows no menu left drawn open.
- A context menu is in the tree only while it is open, listed under the control it belongs to: open it
  with `ui_invoke` action `contextmenu` on that control, then invoke its item (`#Document.Stations.Grid.ShowIn3D`).
- The AvaloniaEdit editor has no AT-SPI text interface: type into it with `uidrive`, read it with
  `ui_get`.
- Keys sent through the in-app server are routed events, not OS input; use `uidrive key` when the
  platform input path itself is under test. `ui_key` first runs a matching `KeyBinding` of the target or
  one of its ancestors, as the keyboard device does, so window shortcuts such as F5 (Compile) work; the
  KeyDown event follows only when no binding took the key.
- The C# suite isolates the profile through `THIDE_PROFILE_DIR`, a development and test variable: when
  it is set, ThIDE's own per-user folders (settings and other roaming files in `<dir>/config`, local data
  in `<dir>/local`, caches in `<dir>/cache`) are under it on every OS, and nothing is read from or written
  to your real ThIDE profile. (`Therion.Core.UserFolders` is the one place that resolves them; software
  installed on the machine is still looked for in the real folders.) On Linux the suite also sets
  `XDG_CONFIG_HOME`, `XDG_DATA_HOME` and `XDG_CACHE_HOME` to the same throw-away home, for what .NET and
  the desktop resolve themselves.
- The C# suite also gives each app a temp folder of its own (`TMPDIR`; `/tmp/thui-<id>`, deleted with
  the app), because ThIDE keeps render jobs, tool probes and viewer models under fixed names in
  `<temp>/ThIDE`, where a ThIDE you have open keeps its own. The folder is short and free of symbolic
  links on purpose: .NET puts Unix sockets in the temp folder, and with a temp path too long for a
  socket path (about 100 bytes) the app never finishes starting. A `uidrive` session does not do this
  yet: its app shares `<temp>/ThIDE` with yours.

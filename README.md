# VSCode Tabs

![VSCode Tabs](docs/tabs.png)

Chrome-style tabs for VS Code windows, on Windows.

Not an extension. A host application that docks your real VS Code windows into a single
tabbed window. Every project keeps its own extension host, terminals, debugger and settings:
full isolation, instant tab switching, no window reload.

## Download

**[Download VSCodeTabs.exe](https://github.com/germaincasse/VSCode-Tabs/releases/latest/download/VSCodeTabs.exe)**
(Windows 10/11 x64, single file, no install and no .NET runtime needed). Older versions are
on the [releases page](https://github.com/germaincasse/VSCode-Tabs/releases).

The executable is not signed, so SmartScreen may warn on first launch: click **More info**,
then **Run anyway**.

## Features

- Captures every open VS Code window on launch, and any new one after that.
- One taskbar entry instead of one per project.
- Tab bar doubles as the title bar: drag to move, double click to maximize, Aero Snap works.
- Tab name taken from the window title (`index.ts - my-project - Visual Studio Code` gives `my-project`).
- **Claude Code activity dots**: spinning blue while Claude works, orange when it finishes,
  red with an exclamation mark when it is waiting on you. Orange and red only show on inactive
  tabs.
- **Per-tab color** from the right-click menu, remembered per project.
- Drag to reorder tabs, order is restored on next launch.
- `+` launches a new VS Code instance, captured automatically.
- Middle click or the cross closes a tab, right click detaches a project to its own window.
- Global shortcuts `Ctrl+Alt+PageUp` / `Ctrl+Alt+PageDown` to cycle tabs.
- On exit, every window goes back to the desktop with its original styles and position.

## Build and run

Requires the .NET 9 SDK or newer.

```powershell
.\run.ps1              # build and launch
.\run.ps1 -Publish     # standalone executable in dist\
```

The application icon is generated, not hand-drawn. Edit and rerun `tools\make-icon.ps1` to
rebuild `src\VSCodeTabs\app.ico`.

Integration tests run against windows they create themselves, yours are never touched:

```powershell
dotnet run --project tests\DockSmokeTest\DockSmokeTest.csproj -c Release
```

To publish a release, push a version tag. GitHub Actions builds `VSCodeTabs.exe` and attaches
it to a new release, which the download link above always points to.

```powershell
git tag v0.2.0
git push origin v0.2.0
```

## How it works

Docking uses `SetParent` to reparent the VS Code window into the host container, after
stripping `WS_POPUP` (incompatible with `WS_CHILD`) and the frame styles that Windows would
otherwise draw inside the container. Original styles, owner, parent and `WINDOWPLACEMENT`
are saved so every window can be handed back exactly as it was taken.

An alternative `owned` mode leaves the window top-level and only makes the host its owner.
It touches no styles at all, but keeps rounded corners, a drop shadow, and lags behind when
the host moves. Set `"DockMode": "owned"` in `settings.json` to try it.

Claude Code activity comes from the session transcripts in `~/.claude/projects`. End of turn
is detected through `stop_reason` on the last `assistant` entry (`end_turn`, `stop_sequence`,
`max_tokens`, `refusal`). Content blocks are not a reliable signal: Claude writes text before
calling a tool, and such entries carry `stop_reason: tool_use`. Elapsed time is not reliable
either: a long tool call writes nothing for a while. A project only shows the orange dot once
it has actually been seen working, so freshly opened projects stay quiet.

## Waiting for you

The red dot means Claude cannot continue without an answer. It has two sources.

**Questions asked through a tool** work out of the box. When the last transcript entry calls
`AskUserQuestion` or `ExitPlanMode`, the turn is parked on you. Configurable through
`ClaudeWaitingTools`.

**Permission prompts** need one hook. Nothing is written to the transcript while a permission
dialog is up, so the app cannot see it on its own. Add this to `~/.claude/settings.json`,
pointing at the script shipped in this repo:

```json
{
  "hooks": {
    "Notification": [
      {
        "matcher": "permission_prompt|agent_needs_input|elicitation_dialog",
        "hooks": [
          {
            "type": "command",
            "command": "powershell -NoProfile -ExecutionPolicy Bypass -File \"C:\\path\\to\\VSCode-Tabs\\tools\\claude-waiting-hook.ps1\""
          }
        ]
      }
    ]
  }
}
```

The script drops a marker file in `%LOCALAPPDATA%\VSCodeTabs\waiting`. The app deletes it as
soon as that project's transcript moves again, which is exactly when the prompt gets answered.
Nothing to clean up.

## Settings

Optional `settings.json` next to the executable. Also written automatically to remember window
geometry, tab colors and tab order.

| Key | Default | Purpose |
| --- | --- | --- |
| `DockMode` | `child` | `child` or `owned` |
| `ProcessNames` | `Code`, `Cursor`, `VSCodium`, ... | Processes to capture |
| `WindowClassPrefixes` | `Chrome_WidgetWin` | Accepted window classes |
| `TitleSuffixes` | `Visual Studio Code`, ... | Stripped from titles to name tabs |
| `AutoCapture` | `true` | Capture new windows on the fly |
| `ClaudeIndicators` | `true` | Claude Code activity dots |
| `ClaudeWaitingTools` | `AskUserQuestion`, `ExitPlanMode` | Tools whose call means Claude is waiting on you |
| `ClaudeStaleAfterMs` | `600000` | Silence after which a stuck turn is treated as abandoned |
| `TabStripHeight` | `36` | Tab bar height |
| `MaxTabWidth` | `240` | Maximum tab width |
| `ContentPadding` | `0` | Padding around the docked window |
| `PollIntervalMs` | `1500` | Safety net that resyncs state |
| `NewWindowCommand` | `code` | Command behind the `+` button |
| `GlobalHotkeys` | `true` | Tab cycling shortcuts |

To target Cursor only:

```json
{ "ProcessNames": ["Cursor"], "TitleSuffixes": ["Cursor"] }
```

## Limitations

- **Windows only.** On macOS, `"window.nativeTabs": true` in VS Code already does this natively.
- **Matching privilege levels.** If VS Code runs elevated and VSCode Tabs does not, capture
  fails and the app says so.
- **Never force kill the process.** Normal exit detaches everything, and crash handlers cover
  unhandled exceptions, but `Stop-Process -Force` would close the captured VS Code windows.
  Send `WM_CLOSE` to shut it down from a script.
- **Project name ambiguity.** Claude Code replaces spaces and path separators with the same
  dash, so a project named `poker` can match the slug of `runout poker`. The longest tab name
  wins.
- **Multi-monitor.** A docked window follows the host. Right click and detach to move a project
  to another screen.

## License

MIT, see [LICENSE](LICENSE).

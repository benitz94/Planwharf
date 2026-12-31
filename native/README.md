# The Planwharf app

The code of the app for Windows and Linux: a native window built with [Avalonia](https://avaloniaui.net/) on .NET 10, with its engine, written in C#, running inside it. It needs no browser and no Node.js. How to use it is in the [user guide](../docs/USER-GUIDE.md).

| Folder | What it is |
|---|---|
| `Planwharf.Native` | The window: chat, panels, alerts, updates |
| `Planwharf.Engine` | The engine: projects, plan, crew, AI tools, quota, phone |
| `Planwharf.Native.Tests`, `Planwharf.Engine.Tests` | Their tests |
| `Planwharf.FakeCli`, `Planwharf.FakeCli.Tests` | Fake AI programs, so that tests never call a real model |
| `porting` | How the engine was moved from JavaScript to C#: [plan](porting/PLAN.md), [rules](porting/README.md) and one sheet per job |

## Build and test

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet test native/Planwharf.Native.Tests
dotnet test native/Planwharf.Engine.Tests
dotnet run --project native/Planwharf.Native
```

The app opens the data folder of the installed one (`%APPDATA%\Planwharf\data`, `~/.config/Planwharf/data`). To try a build without touching your projects, set `PLANWHARF_DATA` to an empty folder first. Use one Planwharf at a time on the same data.

The **Native app** workflow builds and tests the app on Windows and Linux for each pull request, and every merge into `main` publishes a new release.

## Alerts on the computer

Alerts follow changes across every project while the app is running. Opening the app sets the starting point: work that was already finished does not alert again, and a single step that ends does not alert. Waiting for approval, a pause at a checkpoint and a crew that stopped count as needing the owner.

| System | Notification | Attention until opened | Short sound |
|---|---|---|---|
| Windows | Notification area balloon | Taskbar flash | System information sound |
| Linux | `notify-send`, when available | X11 urgency hint | X server bell |

The desktop's own permissions, quiet mode and volume decide how alerts appear and sound. A missing desktop facility is skipped; Planwharf installs nothing and changes no desktop setting. **Settings → Look** has a switch for each kind of alert.

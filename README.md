# 3C+ Tuner for 8BitDo Ultimate 3C+ Wireless Controller

An unofficial Windows app, not made by 8BitDo. It tunes the sticks and triggers, changes what the buttons do, and lets you use the controller as a keyboard and mouse.

![3C+ Tuner showing both sides of the controller and the stick settings](docs/sticks.png)

## What it does

- **Live picture** of the front and back, lit by what you press.
- **Sticks and triggers:** dead zone, full tilt point, smallest output, response curve, and quick presets.
- **Calibration and drift check.** Calibration is saved on your PC, not on the controller.
- **Game mode:** games see a virtual Xbox 360 controller with your settings, button changes, turbo and stick swap.
- **Keyboard and mouse mode:** move the pointer or scroll with a stick, and map buttons to clicks, keys, media keys and your own combinations of up to four keys, such as Ctrl+Shift+S.
- **Vibration:** strength for each motor, swap, off, and test buttons.
- **Profiles for your games:** give each profile one or more games and it loads when one of them is in front. You can import and export profiles.
- **Game types:** pick Story or FPS shooting for a profile to set its sticks and triggers in one click. More types can be added in `src/GameTypes.cs`.
- **Quick mode switching:** hold View and Menu, then press D-pad right or left. Hold both alone for one second to turn the mode off. There is also a keyboard shortcut you can change, and a tray icon.
- **Wireless dropouts:** the mode resumes by itself if the controller is back within 30 seconds.

![The Buttons tab](docs/buttons.png)

![The Profile tab with games and game types](docs/profile.png)

## What you need

- Windows 10 or 11, 64-bit. The .NET Framework 4.8 it uses is included in current versions.
- [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases), for Game mode only. Its project is retired but the last release still works. Everything else runs without it.

The app reads any controller that Windows sees as an Xbox controller. Only the 3C+ over its 2.4 GHz adapter has been tried.

## Build it

There is nothing to download. In PowerShell, from this folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This runs the checks and then makes `3C+ Tuner.exe`, using the C# compiler that comes with Windows.

## Good to know

- **It does not change your controller.** It reads input and sends normal vibration through Windows. It contains no firmware or 8BitDo configuration commands.
- **L4, R4, PL and PR** have no separate signal in Windows, so they cannot be mapped here. Set them on the controller or in 8BitDo's software to copy another button, and they follow that button's settings in this app.
- **Two controllers in Game mode.** Games can see both the real and the virtual controller. If a game reacts twice, choose the virtual one in its settings. Games that read the real controller also see the View, Menu and D-pad presses used for switching.
- **Anti-cheat.** Some games do not allow virtual controllers or remapping, so check the rules of your game first.

## Files

| File | What is in it |
|---|---|
| `src/Core.cs` | Settings, stick and trigger maths, profiles, input loop |
| `src/VirtualPad.cs` | The virtual controller |
| `src/Visuals.cs` | The controller picture, graphs and logo |
| `src/App.cs`, `src/Main.xaml` | The window |
| `src/Mapping.cs` | Recording key combinations, games for each profile |
| `src/GameTypes.cs` | The Story and FPS shooting settings |
| `src/Desktop.cs` | Tray icon, shortcut, on-screen note, settings |
| `src/Tests.cs` | The checks that run on every build |

Profiles are kept in a `profiles` folder next to the app, and the app's own settings in `settings.json`.

## Credits

Written with the help of AI coding tools (Claude and GPT). Not made or endorsed by 8BitDo or Microsoft. Product names belong to their owners.

Released under the [MIT licence](LICENSE).

# Sonidos de Entrada (Input Sounds)

A tiny Windows app that plays a sound of your choice for mouse clicks, scrolling, and every key press. Pick a different sound for each action, or choose one sound and apply it to everything.

Built with C# and the .NET Framework already included with Windows. No installer, no account, no background downloads.

![Sonidos de Entrada](docs/screenshot-es.png)

## Download

1. Open the [latest release](../../releases/latest).
2. Download `SonidosDeEntrada-v1.0.2-win64.zip`.
3. Extract the ZIP to any folder (for example `Documents\Sonidos de Entrada`).
4. Run `Sonidos.exe`.

> Windows may show a SmartScreen warning because the executable is not code-signed. Click **More info** → **Run anyway**. The app does not connect to the internet.

## Features

- **A sound for every action** — left click, right click, middle click, scroll up, scroll down, and any key.
- **One sound for everything** — choose a single file and apply it to all six actions at once.
- **No cut-off sounds** — short WAV files use a low-latency polyphonic mixer, so fast typing and rapid clicks overlap naturally instead of restarting or cutting each other off.
- **Global on/off switch** — the toggle in the toolbar pauses or resumes every sound without losing your settings.
- **English and Spanish UI** — switch languages instantly from the header. The choice is saved.
- **Runs in the notification area** — closing the window keeps the app running in the background, like Steam. Click the tray icon for its own menu: open the window, enable/disable sounds, apply one sound to all actions, start with Windows, or exit.
- **Start with Windows** — optional. The app starts hidden in the notification area.
- **Drag and drop** — drop an audio file directly onto an action row.
- **Portable settings** — everything is stored in `config.txt` next to the executable.
- **One instance only** — launching the app again brings the existing window back.
- **No telemetry** — the app never records, stores, or sends your input.

## How to use

1. Run `Sonidos.exe`.
2. Each action has its own toggle:
   - **Green** = enabled
   - **Gray** = disabled
3. To change a sound:
   - Click **Choose…** and pick an audio file, or
   - drag and drop an audio file onto the row.
4. Click **Test** to hear the assigned sound once.
5. Click **One sound for all**, choose a file, and it will be applied to all six actions (all of them enabled).
6. Use the **Enable** toggle in the toolbar to pause or resume all sounds.
7. Use the **Language** selector in the header to switch between Spanish and English.
8. Closing the window with **X** hides it in the notification area. Click (or right-click) the tray icon to open its menu: **Open window**, **Enable sounds**, **One sound for all…**, **Start with Windows**, and **Exit**. Choose **Exit** to quit completely.

![Tray menu](docs/tray-menu-en.png)

## Supported audio formats

| Format | Playback |
| --- | --- |
| WAV (PCM 8/16/24/32-bit, float32, mono/stereo) | Low-latency mixer for files up to 30 seconds |
| WAV longer than 30 seconds | MediaPlayer |
| MP3, WMA, M4A/AAC, FLAC, OGG, OPUS | MediaPlayer (8-voice pool) |

Some formats depend on the codecs installed in Windows. WAV, MP3, WMA, and AAC work on a standard Windows 10/11 installation.

## Build from source

Requirements:

- Windows 10 or 11
- .NET Framework 4.x (included with Windows)
- No Visual Studio or NuGet packages required

Build:

```bat
compilar.bat
```

The script uses the C# compiler that ships with the .NET Framework and produces `Sonidos.exe` in the project folder. The application icon is embedded from `icono.ico`.

The source is a single file, `Sonidos.cs`, written in C# 5 syntax so it can be compiled by the built-in compiler.

## Configuration

Settings are stored in `config.txt` in the application folder:

```text
# Sonidos de Entrada configuration
# Format: @settings|enabled(1/0)|language(es/en)
#         id|enabled(1/0)|sound_path
@ajustes|1|en
clic_izquierdo|1|sonidos\clic_izquierdo.wav
clic_derecho|1|sonidos\clic_derecho.wav
...
```

- The first line stores the global on/off state and the UI language.
- Each following line stores one action, whether it is enabled, and the sound path.
- Relative paths are resolved from the application folder.
- Delete `config.txt` to restore the default configuration.

## Troubleshooting

**No sound at all**

- Check the **Enable** toggle in the toolbar.
- Check that the action row is enabled (green toggle).
- Make sure the audio file still exists. A missing file is shown in red.
- Check the Windows volume mixer and your default playback device.

**The Test button used to play two sounds**

Fixed in this version: clicks inside the app's own window are ignored by the global sound trigger, so **Test** plays only the selected sound. Clicks in other applications still play normally.

**Windows SmartScreen or antivirus warning**

The executable is not code-signed and it uses global mouse/keyboard hooks to detect input. Some antivirus products flag this behavior heuristically. The app only detects input events and plays local audio files; it does not log, upload, or transmit anything.

**The tray icon is hidden**

Windows 10/11 may place new notification-area icons in the overflow menu (the `^` arrow). Drag the icon out of the overflow, or open **Settings → Personalization → Taskbar → Other system tray icons** and enable it.

**The app does not seem to start**

- If it is already running, launching `Sonidos.exe` again brings the existing window to the front instead of opening a second copy.
- If the window is hidden, click the tray icon and choose **Open window**.
- If startup fails, the app writes a local `error.log` next to the executable. There is no automatic upload; the file stays on your PC.

**Starting with Windows**

The app writes a single value under `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`. No administrator rights are needed. Disable **Start with Windows** in the app to remove it.

If you move the app to another folder, enable **Start with Windows** again so it registers the new path. The checkbox only appears enabled when the stored path matches the current executable.

## Privacy

- No network access.
- No telemetry, analytics, or crash reporting.
- No recording of keystrokes or mouse positions.
- Settings stay in `config.txt` beside the executable.

## License

MIT — see [LICENSE](LICENSE).

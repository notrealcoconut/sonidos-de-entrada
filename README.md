# Sonidos de Entrada (Input Sounds)

A tiny Windows app that plays a sound of your choice for mouse clicks, scrolling, and every key press. Pick a different sound for each action, give individual keyboard keys their own sounds (or silence a key completely) on an on-screen keyboard, or choose one sound and apply it to everything.

Built with C# and the .NET Framework already included with Windows. No installer, no account, no background downloads.

![Sonidos de Entrada](docs/screenshot-es.png)

## Download

1. Open the [latest release](../../releases/latest).
2. Download `SonidosDeEntrada-v1.0.6-win64.zip`.
3. Extract the ZIP to any folder (for example `Documents\Sonidos de Entrada`).
4. Run `Sonidos.exe`.

> Windows may show a SmartScreen warning because the executable is not code-signed. Click **More info** → **Run anyway**. The app does not connect to the internet.

## Features

- **A sound for every action** — left click, right click, middle click, scroll up, scroll down, and any key.
- **Per-key sounds on a visual keyboard** — click **Keys…** to open an on-screen keyboard that follows your active Windows layout. Click any key to give it its own sound; keys with a custom sound are shown in green. Left and right Shift/Ctrl/Alt are independent keys. You can also capture keys that are not drawn on the keyboard (media keys, etc.) with **Another key…**.
- **Silence a key completely** — inside **Keys…**, click **No sound** to mute the selected key so it plays nothing at all, even when **Any key** is enabled. Muted keys are marked with a small red `×`; **Remove** clears both custom sounds and mutes so the key falls back to **Any key**.
- **Remove the sound from the whole keyboard** — inside **Keys…**, click **Remove keyboard sound…** to delete every per-key setting and turn off **Any key**, leaving all keys silent while mouse buttons keep their sounds.
- **One sound for everything** — choose a single file and apply it to all six actions at once. Inside **Keys…**, **One sound for the whole keyboard…** removes every per-key sound (including muted keys) and makes every key use one sound.
- **No cut-off sounds** — short WAV files use a low-latency polyphonic mixer, so fast typing and rapid clicks overlap naturally instead of restarting or cutting each other off.
- **Global on/off switch** — the toggle in the toolbar pauses or resumes every sound without losing your settings.
- **Volume slider with boost** — set the sound level from 0% to 200%. Above 100% the extra range is highlighted in amber and the audio is amplified in software (up to +6 dB) by the mixer, so even quiet sounds can be made louder without touching the system volume. The level is saved in `config.txt`.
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
5. To give individual keys their own sounds, click **Keys…**:
   - The dialog shows a clickable keyboard based on your active Windows layout (including the extra key on ISO keyboards such as Spanish).
   - Click a key to select it (the selected key is red). **Green** keys already have a custom sound; a small green dot means the selected key has one. Keys marked with a small red `×` are muted (shown dark); a selected muted key has a red border, a dark fill, a dim label, and the `×`.
   - Click **Choose sound…** to assign an audio file to the selected key. The key keeps its own sound even if the **Any key** row is turned off; the toolbar **Enable** switch still turns everything on or off.
   - **Test** plays the selected key's own sound (it is disabled if the key has no custom sound, is muted, or its file is missing). **Remove** deletes the key's custom sound or mute so it uses **Any key** again.
   - Click **No sound** to mute the selected key completely: it produces no sound at all, even if **Any key** is enabled. **No sound** is disabled when the key is already muted. Muted keys still respect the toolbar **Enable** switch and volume slider.
   - Keys without a custom sound or mute use the **Any key** row, which must be enabled and point to an existing file.
   - **Another key…** lets you press a key that is not shown on the keyboard (media keys, for example) to select it; **Esc** cancels.
   - **One sound for the whole keyboard…** asks for confirmation if any key has a custom sound or is muted, removes every per-key setting (custom sounds and mutes), and sets the **Any key** sound to the file you pick, so all keys play the same sound. The main window's **One sound for all** only applies to the six action rows and keeps your per-key sounds and muted keys.
   - **Remove keyboard sound…** asks for confirmation if any key has a custom sound or is muted, removes every per-key setting, and turns off the **Any key** row, so the whole keyboard is silent while mouse buttons keep their sounds. The button is disabled when the keyboard already has no sound. To give the keyboard sound again, turn **Any key** back on in the main window or choose a sound with **One sound for the whole keyboard…**.
   - Left and right Shift, Ctrl, and Alt are separate keys and can have different sounds.
6. Click **One sound for all**, choose a file, and it will be applied to all six actions (all of them enabled).
7. Use the **Enable** toggle in the toolbar to pause or resume all sounds.
8. Drag the **Volume** slider (0–200%) to change how loud sounds play. **100%** is the normal level; values above 100% boost the sound and are shown in amber. **0%** silences playback without disabling your actions.
9. Use the **Language** selector in the header to switch between Spanish and English.
10. Closing the window with **X** hides it in the notification area. Click (or right-click) the tray icon to open its menu: **Open window**, **Enable sounds**, **One sound for all…**, **Start with Windows**, and **Exit**. Choose **Exit** to quit completely.

![Tray menu](docs/tray-menu-en.png)

![Sounds per key](docs/teclas-en.png)

## Supported audio formats

| Format | Playback |
| --- | --- |
| WAV (PCM 8/16/24/32-bit, float32, mono/stereo) | Low-latency mixer for files up to 30 seconds; volume boost applies |
| WAV longer than 30 seconds | MediaPlayer (volume capped at 100%) |
| MP3, WMA, M4A/AAC, FLAC, OGG, OPUS up to 60 seconds | Decoded to PCM with Media Foundation and played through the mixer; volume boost applies |
| Compressed files longer than 60 seconds, or formats Media Foundation cannot decode | MediaPlayer 8-voice pool (volume capped at 100%) |

The mixer keeps overlapping sounds complete (up to 32 simultaneous voices) and applies the volume slider gain to each mixed output buffer. Compressed files are decoded once with the Media Foundation Source Reader and cached in memory as 44.1 kHz stereo PCM, so later plays start instantly and follow the same volume and overlap rules as WAV files.

Some formats depend on the codecs installed in Windows. WAV, MP3, WMA, and AAC work on a standard Windows 10/11 installation; OGG/OPUS support requires the corresponding Media Foundation codecs (included in recent Windows 10/11 versions).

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
# Format: @settings|enabled(1/0)|language(es/en)|volume(0-200)
#         id|enabled(1/0)|sound_path
#         @tecla|virtual_key|sound_path   (optional per-key sound)
#         @tecla|virtual_key|              (empty sound_path mutes the key)
@ajustes|1|en|150
clic_izquierdo|1|sonidos\clic_izquierdo.wav
clic_derecho|1|sonidos\clic_derecho.wav
...
tecla|1|sonidos\tecla.wav
@tecla|65|sonidos\clic_izquierdo.wav
@tecla|67|
@tecla|160|sonidos\tecla.wav
```

- The first line stores the global on/off state, the UI language, and the volume percentage (0–200, default 100).
- `config.txt` files created by older versions without the volume field load with volume 100.
- Each action line stores one action, whether it is enabled, and the sound path.
- Optional `@tecla` lines store a custom sound or a mute for one key: the Windows virtual-key code (for example `65` = A, `67` = C, `32` = Space, `160`/`161` = left/right Shift, `179` = media Play/Pause, `192` = `Ñ` on a Spanish layout) and the sound path. Per-key lines are saved sorted after the action rows; `config.txt` files without them load normally.
- An empty sound path (for example `@tecla|67|`) mutes that key: it produces no sound at all, even when the **Any key** row is enabled. **Remove** deletes the line so the key uses **Any key** again.
- The main window's (and tray menu's) **One sound for all** updates the six action lines and keeps all `@tecla` lines, including muted keys. **One sound for the whole keyboard…** inside **Keys…** removes all `@tecla` lines, including muted keys, and sets the `tecla` sound. **Remove keyboard sound…** removes all `@tecla` lines, including muted keys, and sets the `tecla` row to disabled (`tecla|0|...`), leaving the whole keyboard silent until **Any key** is turned back on.
- Relative paths are resolved from the application folder.
- Delete `config.txt` to restore the default configuration.

## Troubleshooting

**No sound at all**

- Check the **Enable** toggle in the toolbar.
- Check that the action row is enabled (green toggle).
- Make sure the audio file still exists. A missing file is shown in red.
- Check the Windows volume mixer and your default playback device.
- If only one key is silent, open **Keys…** and look for a red `×`: that key is muted. Select it and click **Remove** to make it use **Any key** again, or **Choose sound…** to give it its own sound. A muted key stays silent even when **Any key** is enabled; the toolbar **Enable** switch still turns everything off.
- If no key plays sound but mouse clicks do, the keyboard may have been silenced with **Remove keyboard sound…** in **Keys…**. Turn the **Any key** row back on in the main window or use **One sound for the whole keyboard…** inside **Keys…**.

**The volume boost has no effect on a sound**

- The boost above 100% is applied by the mixer. Files longer than 30 seconds (WAV) or 60 seconds (compressed) fall back to MediaPlayer, whose volume cannot exceed 100%.
- If a compressed format cannot be decoded by Media Foundation on your PC (for example OGG or OPUS on an older Windows installation), it also falls back to MediaPlayer and is capped at 100%. WAV, MP3, WMA, M4A/AAC, and FLAC are the most widely supported.
- Volume at 0% mutes playback even when the toolbar switch is on; set it back to 100% or higher.
- If a sound is still too quiet at 200%, its source file has a very low recording level. Normalizing the file or raising the system volume will help further.

**A key with its own sound does not play**

- Per-key sounds are still controlled by the toolbar **Enable** switch and the volume slider.
- If a key is muted (marked with `×`), it stays silent even when **Any key** is enabled; select it and click **Remove** to return it to **Any key** or **Choose sound…** to assign a file.
- If a key shows **Not found: …** in red in the **Keys…** dialog, its file was moved or deleted. **Test** stays disabled until you assign an existing file; **Remove** clears the binding so the key uses **Any key** again. A missing per-key file does not fall back to **Any key**.
- Keys without a custom sound use the **Any key** row, so that row must be enabled (green) and its file must exist.
- A key with its own sound plays even when the **Any key** row is disabled; disabling **Any key** only affects keys without a custom sound.
- The visual keyboard reads your active Windows layout when the dialog opens. If you switch layouts, close and reopen **Keys…**. **Another key…** selects keys that are not drawn on the keyboard (media keys, etc.).
- Numpad keys keep their own sound even when **Num Lock** is off: physical **Num 7**, **Num 8**, etc. are recognized by their key position instead of being treated as Home/Up/PgUp, while the separate arrow and navigation keys keep their own sounds.

**The Test button used to play two sounds**

Fixed in v1.0.1: clicks inside the app's own window are ignored by the global sound trigger, so **Test** plays only the selected sound. Clicks in other applications still play normally.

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

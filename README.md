# Sonidos de Entrada (Input Sounds)

A tiny Windows app that plays a sound of your choice for mouse clicks, scrolling, and keyboard keys. Pick a different sound for each mouse action and give individual keyboard keys their own sounds on an on-screen keyboard. There is no shared "Any key" sound: any key without its own sound stays silent.

Built with C# and the .NET Framework already included with Windows. No installer, no account, no background downloads.

![Sonidos de Entrada](docs/screenshot-es.png)

## Download

1. Open the [latest release](../../releases/latest).
2. Download `SonidosDeEntrada-v1.0.7-win64.zip`.
3. Extract the ZIP to any folder (for example `Documents\Sonidos de Entrada`).
4. Run `Sonidos.exe`.

> Windows may show a SmartScreen warning because the executable is not code-signed. Click **More info** → **Run anyway**. The app does not connect to the internet.

## Features

- **A sound for every mouse action** — left click, right click, middle click, scroll up, and scroll down. Each mouse row has its own toggle.
- **Per-key sounds on a visual keyboard** — click **Keys…** to open an on-screen keyboard that follows your active Windows layout. Click any key to give it its own sound; keys with a custom sound are shown in green. Keys without their own sound stay silent. Left and right Shift/Ctrl/Alt are independent keys. You can also capture keys that are not drawn on the keyboard (media keys, etc.) with **Another key…**.
- **Silence a key completely** — inside **Keys…**, click **No sound** to mute the selected key; muted keys are marked with a small red `×`. **Remove** clears both custom sounds and mutes; either way, a key without its own sound stays silent because there is no fallback sound.
- **Remove the sound from the whole keyboard** — inside **Keys…**, click **Remove keyboard sound…** to delete every per-key setting, leaving all keys silent while mouse buttons keep their sounds.
- **One sound for the whole keyboard** — inside **Keys…**, **One sound for the whole keyboard…** removes every per-key sound (including muted keys) and assigns the file you pick to every key drawn on the visual keyboard as per-key entries, so all of them play the same sound.
- **One sound for every mouse button** — the main window's (and tray menu's) **One sound for all** chooses a single file and applies it to the five mouse actions at once, keeping all your per-key keyboard sounds and mutes.
- **No cut-off sounds** — short WAV files use a low-latency polyphonic mixer, so fast typing and rapid clicks overlap naturally instead of restarting or cutting each other off.
- **Global on/off switch** — the toggle in the toolbar pauses or resumes every sound without losing your settings.
- **Volume slider with boost** — set the sound level from 0% to 200%. Above 100% the extra range is highlighted in amber and the audio is amplified in software (up to +6 dB) by the mixer, so even quiet sounds can be made louder without touching the system volume. The level is saved in `config.txt`.
- **English and Spanish UI** — switch languages instantly from the header. The choice is saved.
- **Runs in the notification area** — closing the window keeps the app running in the background, like Steam. Click the tray icon for its own menu: open the window, enable/disable sounds, apply one sound to every mouse button, start with Windows, or exit.
- **Start with Windows** — optional. The app starts hidden in the notification area.
- **Drag and drop** — drop an audio file directly onto a mouse action row.
- **Portable settings** — everything is stored in `config.txt` next to the executable.
- **One instance only** — launching the app again brings the existing window back.
- **No telemetry** — the app never records, stores, or sends your input.

## How to use

1. Run `Sonidos.exe`.
2. Each mouse action has its own toggle:
   - **Green** = enabled
   - **Gray** = disabled
3. To change a sound:
   - Click **Choose…** and pick an audio file, or
   - drag and drop an audio file onto the row.
4. Click **Test** to hear the assigned sound once.
5. To give individual keys their own sounds, click **Keys…**:
   - The dialog shows a clickable keyboard based on your active Windows layout (including the extra key on ISO keyboards such as Spanish).
   - Click a key to select it (the selected key is red). **Green** keys already have a custom sound; a small green dot means the selected key has one. Keys marked with a small red `×` are muted (shown dark); a selected muted key has a red border, a dark fill, a dim label, and the `×`.
   - Click **Choose sound…** to assign an audio file to the selected key. Keys without their own sound stay silent; the toolbar **Enable** switch still turns everything on or off.
   - **Test** plays the selected key's own sound (it is disabled if the key has no custom sound, is muted, or its file is missing). **Remove** deletes the key's custom sound or mute; the key then stays silent.
   - Click **No sound** to mute the selected key completely: it stores an explicit mute marker and plays nothing. **No sound** is disabled when the key is already muted. Muted keys still respect the toolbar **Enable** switch and volume slider.
   - Keys without a custom sound are silent at all times. There is no "Any key" row or shared fallback sound: assign a sound to a key (or use **One sound for the whole keyboard…**) to make it play.
   - **Another key…** lets you press a key that is not shown on the keyboard (media keys, for example) to select it; **Esc** cancels.
   - **One sound for the whole keyboard…** asks for confirmation if any key has a custom sound or is muted, removes every per-key setting (custom sounds and mutes), and assigns the file you pick to every key drawn on the visual keyboard, so all drawn keys play the same sound. Keys that are not drawn on the keyboard (for example media keys added with **Another key…**) need their own sound. The main window's **One sound for all** only applies to the five mouse actions and keeps your per-key sounds and mutes.
   - **Remove keyboard sound…** asks for confirmation if any key has a custom sound or is muted, removes every per-key setting, and leaves the whole keyboard silent while mouse buttons keep their sounds. The button is disabled when the keyboard already has no sound. To give the keyboard sound again, use **One sound for the whole keyboard…** or assign sounds to keys one by one.
   - Left and right Shift, Ctrl, and Alt are separate keys and can have different sounds.
6. Click **One sound for all**, choose a file, and it will be applied to all five mouse actions (all of them enabled). Per-key keyboard sounds and muted keys are kept.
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
#         @tecla|virtual_key|sound_path   (per-key sound; keys without a line stay silent)
#         @tecla|virtual_key|              (empty sound_path mutes the key)
@ajustes|1|en|150
clic_izquierdo|1|sonidos\clic_izquierdo.wav
clic_derecho|1|sonidos\clic_derecho.wav
clic_medio|1|sonidos\clic_medio.wav
rueda_arriba|1|sonidos\rueda_arriba.wav
rueda_abajo|1|sonidos\rueda_abajo.wav
@tecla|65|sonidos\clic_izquierdo.wav
@tecla|67|
@tecla|160|sonidos\tecla.wav
```

- The first line stores the global on/off state, the UI language, and the volume percentage (0–200, default 100).
- `config.txt` files created by older versions without the volume field load with volume 100.
- Each mouse action line stores one action, whether it is enabled, and the sound path. There are five mouse action rows: `clic_izquierdo`, `clic_derecho`, `clic_medio`, `rueda_arriba`, and `rueda_abajo`.
- Optional `@tecla` lines store a custom sound or a mute for one key: the Windows virtual-key code (for example `65` = A, `67` = C, `32` = Space, `160`/`161` = left/right Shift, `179` = media Play/Pause, `192` = `Ñ` on a Spanish layout) and the sound path. Per-key lines are saved sorted after the action rows; `config.txt` files without them load normally. Keys without an `@tecla` line stay silent. Legacy `tecla|...` lines from versions up to v1.0.6 (the old "Any key" row) are ignored when loading and dropped the next time the configuration is saved.
- An empty sound path (for example `@tecla|67|`) mutes that key and is shown with a red `×`: it produces no sound at all. **Remove** deletes the line; the key remains silent because keys without a custom sound have no fallback.
- The main window's (and tray menu's) **One sound for all** updates the five mouse action lines and keeps all `@tecla` lines, including muted keys. **One sound for the whole keyboard…** inside **Keys…** removes all `@tecla` lines and creates a new `@tecla` entry for every key drawn on the visual keyboard, pointing to the chosen file. **Remove keyboard sound…** removes all `@tecla` lines, leaving the whole keyboard silent with no fallback.
- Relative paths are resolved from the application folder.
- Delete `config.txt` to restore the default configuration.

## Troubleshooting

**No sound at all**

- Check the **Enable** toggle in the toolbar.
- Check that the mouse action row is enabled (green toggle).
- Make sure the audio file still exists. A missing file is shown in red.
- Check the Windows volume mixer and your default playback device.

**No keyboard key plays sound but mouse clicks do**

- Keys only play if they have their own sound. Open **Keys…** and look for green keys; keys without a custom sound stay silent by design, and there is no "Any key" row to turn on.
- Select a key and click **Choose sound…** to assign a file, or use **One sound for the whole keyboard…** to give every drawn key the same sound.
- A key marked with a red `×` is muted. Select it and click **Remove** to clear the mute (the key stays silent until you assign a sound) or **Choose sound…** to give it its own sound. A muted key is always silent; the toolbar **Enable** switch still turns everything off.
- If the whole keyboard was silenced with **Remove keyboard sound…**, use **One sound for the whole keyboard…** inside **Keys…** or assign sounds to individual keys.

**The volume boost has no effect on a sound**

- The boost above 100% is applied by the mixer. Files longer than 30 seconds (WAV) or 60 seconds (compressed) fall back to MediaPlayer, whose volume cannot exceed 100%.
- If a compressed format cannot be decoded by Media Foundation on your PC (for example OGG or OPUS on an older Windows installation), it also falls back to MediaPlayer and is capped at 100%. WAV, MP3, WMA, M4A/AAC, and FLAC are the most widely supported.
- Volume at 0% mutes playback even when the toolbar switch is on; set it back to 100% or higher.
- If a sound is still too quiet at 200%, its source file has a very low recording level. Normalizing the file or raising the system volume will help further.

**A key with its own sound does not play**

- Per-key sounds are still controlled by the toolbar **Enable** switch and the volume slider.
- If a key is muted (marked with `×`), it stays silent. Select it and click **Remove** to clear the mute (the key stays silent until it has a sound), or **Choose sound…** to assign a file.
- If a key shows **Not found: …** in red in the **Keys…** dialog, its file was moved or deleted. **Test** stays disabled until you assign an existing file; **Remove** clears the binding. A missing per-key file does not fall back to anything, so the key stays silent.
- Keys without a custom sound stay silent at all times; there is no fallback sound to check.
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

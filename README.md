# Qobuz Lyrics

Synced, scrolling lyrics for whatever is playing in the **Qobuz desktop app on Windows**.

![Qobuz Lyrics: the main window and the mini bar](docs/screenshot.png)

- Follows the song automatically, with the current line highlighted
- Synced lyrics from [LRCLIB](https://lrclib.net), a free, open lyrics database
- Timing nudges (per song or for all songs), or double-click a line to sync to it
- Mini mode: a small, always-on-top, borderless bar
- Pick other matches or search lyrics yourself; choices are remembered per song
- Tiny (about 110 KB), no install, no account, no admin rights

## Download

Grab `QobuzLyrics.exe` from the [Releases](../../releases) page, unzip it anywhere and run it, then play something in Qobuz.

Windows may show "Windows protected your PC" because the app isn't code-signed. Click **More info → Run anyway**, or build it yourself from source (see below).

Requires Windows 10 or 11. It runs on .NET Framework 4.8, which is built into Windows.

## How it works

Since version 7.2, the Qobuz Windows app no longer reports what's playing to Windows' media controls. So Qobuz Lyrics:

1. reads the Qobuz window title, which shows `Song - Artist` while a track is loaded
2. reads the playback position Qobuz saves about every 10 seconds in `%APPDATA%\Qobuz\player-0.json`, and keeps time itself in between
3. looks the song up on LRCLIB and scrolls the lyrics in time

It only reads; it never modifies Qobuz. If Qobuz shows up in Windows' media controls (a future update, or the Qobuz web player in a browser with "Also follow other players" turned on), the app uses that instead, and timing becomes exact.

**Limits:** after a seek or pause, the lyrics can take up to about 10 seconds to catch up. Lyrics coverage depends on LRCLIB.

## Using it

| | |
|---|---|
| Hover buttons | Earlier / Later (0.25 s), Other lyrics, Pin, Mini |
| Double-click a line | Sync the timing to that line right now |
| `]` / `[` | Lyrics earlier / later (Shift: all songs) |
| `N` / `F5` | Other lyrics / reload |
| `M` / `T` | Mini mode / always on top |
| `+` `-` `0` | Text size |
| Right-click | Everything else: search lyrics, opacity, start with Windows, diagnostics |

Settings live in `%APPDATA%\QobuzLyrics`, and saved lyrics in `%LOCALAPPDATA%\QobuzLyrics\cache`.

## Reporting a problem

Right-click → **Copy diagnostic info** and paste it into an issue. Your Windows user name, profile path and computer name are removed automatically. The output does include the song that's playing.

## Building from source

No Visual Studio needed. Double-click `build.cmd`, which uses the C# compiler that ships with Windows (`csc.exe` from .NET Framework 4.x). The code is plain C# 5 / WinForms with no dependencies.

`test.cmd` builds and runs the tests (LRC parsing, title parsing, lyrics matching, and a simulation of Qobuz's position saves).

`QobuzLyrics.exe --demo` shows a fake song with placeholder lyrics, so you can try the window without Qobuz.

## Credits

- [LRCLIB](https://lrclib.net) for the lyrics
- [QobuzRPC](https://github.com/Akis-Projects/QobuzRPC) and [qobuz-rpc](https://github.com/matthewprince/qobuz-rpc), whose code showed that the window title and `player-0.json` can be used to follow Qobuz

## Disclaimer

Not affiliated with or endorsed by Qobuz. Qobuz is a trademark of its owner.

## License

MIT, see [LICENSE](LICENSE).

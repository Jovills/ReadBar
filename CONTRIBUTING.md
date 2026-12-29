# Contributing to ReadBar

Thank you for helping! ReadBar is made for people with dyslexia, so please keep things simple, clear and offline.

## Build

- **Windows:** double-click `src/build.bat`. It uses the C# compiler that comes with Windows; nothing to install.
- **Linux / macOS:** install Mono and run `src/build.sh`.

Both write `src/bin/ReadBar.exe` and `src/bin/ReadBarVoice32.exe`. Copy them into the `ReadBar` folder and start `ReadBar.exe`.

## Test

Run `tests/run.sh` (needs Mono). It checks text splitting, word timing, read-while-typing, the pronunciation list,
Danish numbers, AUTO language, audio speed/pitch and the updater. Add a check when you change one of these.

## Release

1. Bump `App.Version` in `src/ReadBar/App.cs` (MAJOR.MINOR.PATCH) and add a section to `CHANGELOG.md`.
2. Build, then copy `src/bin/ReadBar.exe` and `src/bin/ReadBarVoice32.exe` into `ReadBar/`.
3. Run `python3 tools/make_manifest.py`, commit and push to `main`.

Everyone's ReadBar picks up the new version by itself (it reads `ReadBar/update.txt` on `main`).

See [ARCHITECTURE.md](ARCHITECTURE.md) for where things are in the code.

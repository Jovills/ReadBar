# Working on ReadBar

- Code: `src/ReadBar/**/*.cs` (C# 5, .NET Framework 4.6.2 API, WinForms, x64) and `src/ReadBarVoice32/` (32-bit helper).
  See ARCHITECTURE.md for the map, CONTRIBUTING.md for build / test / release.
- Build with `src/build.sh` (against the real .NET Framework API, never Mono's own libraries:
  Mono has methods Windows lacks, which crash ReadBar on start).
- Run `tests/run.sh` before releasing.
- Release: bump `App.Version` in `src/ReadBar/App.cs`, add to CHANGELOG.md, copy `src/bin/*.exe` into `ReadBar/`,
  run `python3 tools/make_manifest.py`, commit and push to `main`. Users' ReadBar updates itself from `ReadBar/update.txt`.
- Keep everything offline and open source; check licenses before adding voices or data.

# Working on ReadBar

- The program is one C# 5 file: `src/ReadBar.cs` (.NET Framework 4.x, WinForms, x64).
- Build against the real .NET Framework API, never Mono's own libraries
  (Mono has methods Windows lacks, which crash ReadBar on start): `src/build.sh`.
- Bump `App.Version` in `src/ReadBar.cs` (MAJOR.MINOR.PATCH) and add a line to CHANGELOG.md.
- After any change to the `ReadBar/` folder: copy the new `ReadBar.exe` there,
  run `python3 tools/make_manifest.py`, then commit and push to `main`.
  Users' ReadBar updates itself from `ReadBar/update.txt` on `main`.
- Keep everything offline and open source; check licenses before adding voices or data.

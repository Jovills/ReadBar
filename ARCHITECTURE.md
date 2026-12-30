# How ReadBar's code is organised

ReadBar is a small Windows program in C# 5 for the .NET Framework 4.x (WinForms).
It has no outside libraries beyond the DLLs in the `ReadBar` folder, and everything runs offline.

```
src/
  ReadBar/                    the main program (ReadBar.exe)
    App.cs                    version number and Main()
    Core/
      Native.cs               Windows functions ReadBar calls (app bar, hotkeys, sound output)
      Log.cs                  log file in %APPDATA%\ReadBar\log.txt
      Settings.cs             all settings, saved in %APPDATA%\ReadBar\settings.txt
    Audio/
      WavePlayer.cs           plays sound and knows which piece of text is playing right now
      Audio.cs                speed (time-stretch), pitch, treble, trimming silence
    Speech/
      Speech.cs               the reading engine: voices, speed planning, reading sentence by sentence,
                              word timing for highlighting, saving to a WAV file
      Sherpa.cs               the built-in offline voices (sherpa-onnx engine)
      Voice32Client.cs        talks to ReadBarVoice32.exe for Windows voices that only work in 32-bit programs
      LangDetect.cs           AUTO language: which words are Danish and which are English
      DanishText.cs           numbers and symbols into Danish words (for the Danish built-in voice)
    Text/
      TextSplit.cs            cleans copied text and splits it into sentences with their positions
                              (ReadChunk, Session, PieceInfo)
    Features/
      Updater.cs              automatic updates from GitHub (update.txt with SHA-256 per file)
      Shortcuts.cs            the list of keyboard shortcuts and their default keys
      Ocr.cs                  picture reader (Tesseract)
      Typing.cs               read while typing (TypingBuffer decides what to say, TypingHook watches keys)
      Lexicon.cs              your pronunciation list
    UI/
      Controls.cs             FlatButton (drawn icons) and SpeedSlider
      MainForm.cs             the bar: buttons, layout, docking to a screen edge, dragging
      MainForm.Reading.cs     reading highlighted text and pictures, reading window, back / forward / repeat
      MainForm.Features.cs    read while typing, read when copying, save as sound, Features window
      MainForm.Keys.cs        keyboard shortcuts
      MainForm.Updates.cs     update checks and installing
      MainForm.Menu.cs        the gear button: opens SettingsForm
      ReaderForm.cs           the follow-along reading window (ReaderView draws the text and highlights)
      SettingsForm.cs         the Settings window (everything in one place)
      ReadableText.cs         SelectableLabel (text you can highlight) and reading a window's text aloud
      FeaturesForm.cs, VoiceSettingsForm.cs, ShortcutsForm.cs, PronunciationForm.cs,
      SnipForm.cs (draw a box for the picture reader), ProgressForm.cs
  ReadBarVoice32/
    ReadBarVoice32.cs         separate 32-bit helper program for old 32-bit Windows voices
tests/
  Tests.cs, run.sh            checks of the logic (no voices or Windows needed)
tools/
  make_manifest.py            writes ReadBar/update.txt for the updater
ReadBar/                      the ready-to-run program that users download
```

## How reading works

1. **Get the text.** `MainForm.Reading.cs` copies the highlighted text with Ctrl+C and puts the clipboard back
   (or the picture reader turns a screen area into text with `Ocr`).
2. **Split it.** `TextSplit.Clean` joins wrapped lines; `TextSplit.Chunks` makes one `ReadChunk` per sentence,
   remembering where it is in the text. A `Session` is the text plus its sentences.
3. **Make sound.** `Speech.StartAt` runs on the speech thread. For each sentence it
   - splits Danish and English words (`LangDetect`) when AUTO is on,
   - applies your pronunciation list (`Lexicon`),
   - picks a voice speed and how much to time-stretch to hit the words-per-minute (`Speech.Plan`),
   - synthesises with the voice (`Sherpa`, Windows SAPI, or `Voice32Client`),
   - trims silence and changes speed, pitch and treble (`Audio`),
   - works out roughly when each word is said (`Speech.MakeInfo` -> `PieceInfo`),
   - queues it in `WavePlayer`, tagged with its `PieceInfo`.
4. **Follow along.** Every 50 ms `MainForm.ReaderTick` asks `Speech.Playing` which piece and word is playing
   (from the sound card's real position) and the `ReaderView` highlights it.

Saving to a sound file uses the same steps, but writes the pieces to a WAV file instead of the player.

## Adding things

- **A keyboard shortcut:** add an id, a name and a default key in `Shortcuts.cs`, then handle the id in
  `MainForm.OnHotkeyId` (`MainForm.Keys.cs`).
- **A feature that can be switched on and off:** add a setting in `Settings.cs` (field, load, save),
  a checkbox in `FeaturesForm.cs` (and `SettingsForm.cs` if it is used often), and apply it in `MainForm.ApplyFeatures`.
- **A built-in voice:** add a folder in `ReadBar/voices/` with `model.onnx`, `tokens.txt` and a `voice.ini`
  (`name=`, `lang=da` or `en`, and `espeak=..\espeak-ng-data` for Piper voices). Check that its license allows sharing.
- **A language:** `LangDetect` and `DanishText` are Danish/English only today; voices only need `lang=`.

## Rules

- C# 5 only (the compiler that ships with Windows), .NET Framework 4.6.2 API only.
  Always build with `src/build.sh` or `src/build.bat`: Mono's own libraries have methods Windows lacks,
  and a build against them crashes on start.
- Offline and open source: nothing is sent anywhere except the update check to GitHub.
- Keep the UI simple and readable for people with dyslexia: big buttons, icons, short words.

# ReadBar versions

## 2.4.0
- Hide ReadBar with a key: **Ctrl + Alt + H** hides the bar (and the reading window) and shows it again. Change the key in Settings → Hide ReadBar → Change the key, or in Keyboard shortcuts.
- Settings has a new "Hide ReadBar" section with a Hide now button.
- Starting ReadBar.exe again while it is hidden brings it back.

## 2.3.0
- All text in all of ReadBar's windows can be highlighted and read with F2: Settings, Features, Voices and sound, Keyboard shortcuts, How words are said and the progress window. The text next to every checkbox and round choice button, and the explanation under every big button, can be highlighted too.
- Open a choice list, point at a choice and press F2: ReadBar reads it.
- "Read this window aloud" in every settings window; it reads each row from left to right.
- In the pronunciation list, click a cell and press F2 to hear it.

## 2.2.0
- The text in the Settings and Features windows can be highlighted with the mouse; press F2 to hear it.
- Point at any button, checkbox or choice in ReadBar's windows and press F2: ReadBar reads it (and says if a switch is on or off).
- "Read this window aloud" button at the top of the Settings and Features windows.

## 2.1.1
- Fixed: pressing update right after a new version was published could say "up to date", because GitHub keeps copies of files for up to 5 minutes. ReadBar now asks GitHub for the newest version first and downloads exactly that.

## 2.1.0
- Red X on the bar closes ReadBar in one click.
- The gear button opens a Settings window with big, readable text instead of a small menu: voices, features, shortcuts, quick on/off switches, position, bar size, start with Windows, updates and Exit.

## 2.0.1
- The code is split into small files by topic (`src/ReadBar/...`) so it is easier for others to build on. ARCHITECTURE.md explains where everything is; CONTRIBUTING.md explains how to build, test and release.
- Automatic tests (`tests/run.sh`).
- No changes to how ReadBar works.

## 2.0.0
Every feature below can be switched on and off in **⚙ → Features...**, with quick ticks in the ⚙ menu, and most have a keyboard shortcut.
- **Follow along:** a reading window shows the text in big letters and highlights the word being read and its sentence. It scrolls by itself. Click any word to read from there. Text size, font and five colour themes (cream, yellow, white, light blue, dark).
- **Back / forward / repeat:** buttons on the bar and in the reading window jump one sentence back or forward. Repeat reads the sentence again (F6, like CD-ORD).
- **Read while typing:** letters, words, sentences, or words and sentences are read as you type. Normal Windows password boxes are never read.
- **Your pronunciation list:** teach ReadBar how to say names, abbreviations or words it gets wrong (for example "CS2" → "C S to"), for Danish, English or both.
- **Save as a sound file:** turn highlighted text (or the text in the reading window) into a WAV file, with progress and cancel.
- **Read when copying:** press Ctrl + C on any text and ReadBar reads it.
- **Bar size:** small, normal, large or extra large.

## 1.10.0
- Update button next to the gear: click it to check for updates right away. Blue = normal, yellow = checking/downloading, green = update ready (installs as soon as reading stops).

## 1.9.1
- Fixed: Anne (and other CD-ORD voices) did not speak. Their engine writes debug text to the console, which mixed with the sound sent back to ReadBar. The helper now sends that text to nowhere, and ReadBar skips anything before the real reply.

## 1.9.0
- The version number is shown on the bar, next to the gear, and at the top of the ⚙ menu.
- After an automatic update the bar shows the new version for a few seconds.

## 1.8.0
- Uses Windows voices that only work in 32-bit programs (for example Anne, Stine and Claire installed with CD-ORD), through the small helper `ReadBarVoice32.exe`.

## 1.7.0
- Automatic updates from GitHub: only changed files are downloaded and checked, then ReadBar restarts when it is not reading.

## 1.6.0
- Danish and English men's voices.
- **Voices and sound** window: choose voices, test them, and change pitch, expression, treble, pause between sentences and volume.

## 1.5.0
- **AUTO** language: finds Danish and English words and reads each part in the right voice.

## 1.4.0
- Published on GitHub as open source. New English woman's voice (Kristin, public domain).
- Fixed: ReadBar closed straight away on start.

## 1.3.0
- Picture reader (OCR): draw a box around text in an image and it is read aloud.
- **Keyboard shortcuts** window: change every shortcut.

## 1.2.0
- New look like CD-ORD: one row along the top, green read button that becomes pause, blue speed slider. F2 read, F3 pause, F4 stop.

## 1.1.0
- Built-in offline voices (Danish and English women), nothing to install.

## 1.0.0
- First version: highlight text and press Read, 80–1000 words per minute, English and Danish, docks to any screen edge.

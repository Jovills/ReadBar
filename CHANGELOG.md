# ReadBar versions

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

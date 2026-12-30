# ReadBar

**ReadBar reads text on your screen out loud.** It is made for people with dyslexia. It is free, open source and works **100 % offline**: no account, no internet, nothing to install.

## ⬇️ Download

### [**Download the latest ReadBar (ZIP)**](https://github.com/Jovills/readbar/archive/refs/heads/main.zip)

1. Download the ZIP above.
2. Right-click it and choose **Extract All**.
3. Open the folder **`readbar-main` → `ReadBar`** and double-click **`ReadBar.exe`**.

Keep all the files in the `ReadBar` folder together.
If Windows shows a blue warning, click **More info** → **Run anyway**.

Needs Windows 10 or 11 (64-bit).

### Automatic updates

You only need to download it once. ReadBar checks GitHub when it starts and every 30 minutes. When there is a new version, it downloads only the files that changed, checks each one, and restarts itself when it is not reading. Your settings are kept. It only asks GitHub for the file list; nothing about you or your text is sent. Turn it off in **⚙ → Update automatically**.

## What it does

| | |
|---|---|
| ▶ **Read** | Highlight text in any program and press the green button or **F2**. Press again to pause. |
| ■ **Stop** | The red square or **F4**. |
| **[T] Picture reader** | Press the button or **F7**, then drag a box around text in a picture, video or scan. ReadBar reads it. |
| **Follow along** | A reading window shows the text in big letters and highlights each word as it is read. Click a word to read from there. |
| **Back / forward / repeat** | Jump one sentence back or forward, or hear it again (F6). |
| **Read while typing** | Hear letters, words or sentences as you type them. |
| **Read when copying** | Press Ctrl + C on any text and it is read. |
| **Pronunciation list** | Teach ReadBar how to say names and abbreviations. |
| **Save as sound** | Turn text into a WAV sound file to listen to later. |
| **Speed** | Drag the blue knob or scroll the mouse wheel: **80 – 1000 words per minute**. |
| **EN / DA / AUTO** | English, Danish, or **AUTO**: ReadBar finds the Danish and English words itself and reads each part in the right voice, even inside one sentence. |
| **Voices** | A woman and a man for both Danish and English. ReadBar can also use voices already installed on your PC, including older 32-bit voices (for example ones installed with CD-ORD). |
| **Sound** | Change pitch, expression, treble, pause between sentences and volume, so it suits your ears. |
| **✕ Close** | The red X closes ReadBar. |
| **⚙ Settings** | **Voices and sound...**, **Features...** (switch every feature on or off), **Keyboard shortcuts...**, bar size, screen edge, start with Windows. |

The bar sits along the edge of the screen like the Windows taskbar and stays on top. Drag the dotted handle to move it to another edge.

### Default keyboard shortcuts

| Action | Key |
|---|---|
| Read highlighted text | F2 |
| Pause / continue | F3 |
| Stop | F4 |
| Read text in a picture | F7 |
| Repeat the sentence | F6 |
| Read / stop with one key | Ctrl + Shift + Space |
| Hide / show ReadBar | Ctrl + Alt + H |

Change them in **⚙ → Keyboard shortcuts...**

## Build it yourself

The code is split into small files by topic in [`src/ReadBar`](src/ReadBar). See [ARCHITECTURE.md](ARCHITECTURE.md) for a map of the code and [CONTRIBUTING.md](CONTRIBUTING.md) for how to build, test and release.

- **On Windows:** double-click `src/build.bat`. It uses the C# compiler that comes with Windows.
- **On Linux / macOS:** `src/build.sh` (needs Mono). Tests: `tests/run.sh`.

## Credits

ReadBar is MIT licensed (see [LICENSE](LICENSE)). It includes these open-source parts. Details are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

- Speech engine: [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) and [ONNX Runtime](https://github.com/microsoft/onnxruntime)
- Danish woman: Coqui VITS model trained on [Mozilla Common Voice](https://commonvoice.mozilla.org) (Danish)
- Danish man: [Piper](https://github.com/rhasspy/piper) "talesyntese", trained on the CC0 [NST Danish](https://www.nb.no/sprakbanken/en/resource-catalogue/oai-nb-no-sbr-21/) recordings
- English woman: Piper "Kristin", trained on public-domain [LibriVox](https://librivox.org) recordings
- English man: Piper "Joe", trained on the CC0 [NabuCasa voice dataset](https://github.com/NabuCasa/voice-datasets)
- AUTO language: word lists from [wordfreq](https://github.com/rspeer/wordfreq) (data CC BY-SA 4.0)
- Picture reader (OCR): [Tesseract](https://github.com/tesseract-ocr/tesseract) with the [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) Danish and English data

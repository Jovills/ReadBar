# Third-party components

The `ReadBar` folder contains these components. ReadBar's own code is MIT licensed; each component below keeps its own license.

| Component | Files | License |
|---|---|---|
| sherpa-onnx 1.13.8 (k2-fsa) | `sherpa-onnx-c-api.dll` | Apache 2.0 |
| ONNX Runtime (Microsoft) | `onnxruntime.dll`, `onnxruntime_providers_shared.dll` | MIT |
| eSpeak NG phoneme data | `voices/espeak-ng-data` | GPL 3.0 |
| Danish woman: Coqui TTS VITS `da/cv/vits` | `voices/da-kvinde` | Coqui TTS model, trained on Mozilla Common Voice (CC0) |
| English woman: Piper `en_US-kristin-medium` | `voices/en-woman/model.onnx` | Trained on LibriVox recordings (public domain) |
| Danish man: Piper `da_DK-talesyntese-medium` | `voices/da-mand/model.onnx` | Trained on NST Danish speech data (CC0) |
| English man: Piper `en_US-joe-medium` | `voices/en-man/model.onnx` | Trained on NabuCasa voice dataset (CC0) |
| Tesseract OCR 5.5 | `ocr/tesseract55-*.dll` | Apache 2.0 |
| Leptonica and image libraries (libpng, libjpeg, libtiff, libwebp, openjpeg, zlib, zstd, lz4, liblzma, bzip2, libdeflate, giflib, LERC, libarchive, libxml2, libiconv, libcurl, libssh2, OpenSSL, libpsl, ICU) | `ocr/*.dll` | Their own open-source licenses (BSD/MIT/zlib/Apache style) |
| Microsoft Visual C++ runtime | `ocr/vcruntime140*.dll`, `ocr/msvcp140-*.dll` | Microsoft redistributable |
| tessdata_fast (Danish, English) | `ocr/tessdata` | Apache 2.0 |
| Word frequencies from wordfreq (Robyn Speer) | `lang/lang.tsv` | CC BY-SA 4.0 (data); the file is a derived list and is shared under the same license |

The OCR DLLs come from the `tesserocr` 2.13.0 Windows wheel on PyPI.

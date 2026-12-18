# Software that ships inside Showflow

| Component | Licence | How it is used |
|---|---|---|
| [FFmpeg](https://ffmpeg.org) 8.1 with x264, libvpx and others, [built by BtbN](https://github.com/BtbN/FFmpeg-Builds) | GPL 3 | A separate program that Showflow runs. Source: the FFmpeg and build repositories, at the versions named in `packaging/fetch-ffmpeg.sh` |
| [Avalonia](https://avaloniaui.net) | MIT | Interface |
| [.NET](https://dot.net) | MIT | Runtime |
| [SkiaSharp / Skia](https://github.com/mono/SkiaSharp) | MIT / BSD 3 | Drawing |
| [NAudio](https://github.com/naudio/NAudio) | MIT | Windows sound capture |
| [OpenAL Soft](https://openal-soft.org) | LGPL 2 or later | Sound playback, as a replaceable library |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) through [Whisper.net](https://github.com/sandrohanea/whisper.net) | MIT | Speech recognition. Models are downloaded on request and are not included |
| [Figtree](https://github.com/erikdkennedy/figtree) | OFL 1.1, see `src/Showflow.App/Fonts/OFL.txt` | Typeface |
| [Inter](https://rsms.me/inter/) | OFL 1.1 | Fallback typeface |
| [Lucide](https://lucide.dev) | ISC | Icons |

On Linux, the capture helper uses the system's own PipeWire and GLib.

## ONNX Runtime

Runs the on-device text models. MIT License, Copyright (c) Microsoft Corporation. https://github.com/microsoft/onnxruntime

## PaddleOCR models (downloaded on first use)

PP-OCRv4 mobile text detection and English recognition models, by the PaddlePaddle authors, Apache License 2.0
(https://github.com/PaddlePaddle/PaddleOCR). ONNX conversions published by the oar-ocr project, Apache License 2.0
(https://github.com/GreatV/oar-ocr). Downloaded from that project's GitHub release v0.3.0 and checked against fixed SHA-256 hashes.

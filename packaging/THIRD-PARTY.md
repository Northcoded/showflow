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
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) | MIT | Runs the on-device text models |
| [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) PP-OCRv4 models, ONNX copies from [oar-ocr](https://github.com/GreatV/oar-ocr) | Apache 2.0 | Reading text on screen. Downloaded on request from oar-ocr's GitHub release v0.3.0, checked by SHA-256, and not included |

On Linux, the capture helper uses the system's own PipeWire and GLib.


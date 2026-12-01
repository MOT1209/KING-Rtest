# Phase 7 — Library editing, shortcuts and polish

| Item | What was done |
|---|---|
| Thumbnails | The library shows Windows shell thumbnails (same as File Explorer), cached in `%LocalAppData%\KINGRecorder\thumbnails` by path, size and modification time. |
| Trim | `MediaFoundationEditor.TrimAsync` copies the compressed samples of a range into a new MP4 through a source reader and a pass-through sink writer: no re-encoding, no quality loss. The cut starts at the key frame at or before the chosen start (`TrimTimeline`). |
| GIF export | `ExportGifAsync` decodes the range as RGB32, box-downscales to 640 px and writes 10 fps, at most 30 s, with the dependency-free `GifWriter` (GIF89a, LZW, 6×7×6 palette with ordered dithering). |
| Shortcuts | `HotkeyGesture` parses shortcuts such as `Ctrl+Shift+R`, `Alt+F9` or `PrtSc`; the setup panel edits the three shortcuts and invalid text keeps the previous one. |
| Click rings in window mode | The window's current visible bounds are read per frame, so rings follow a window that moves. |
| Prototype | The unused React prototype and its web tooling files were removed (still in git history). |
| Icon | `Assets/KingRecorder.ico` (gold crown, red record dot) on the executable, windows, tray and installer. |

Unit tests cover the GIF encoder (LZW round trip through a reference decoder), the scaler, the trim timeline, the
shortcut parser and output naming. Trimming and GIF export run Media Foundation and need a manual check on Windows.

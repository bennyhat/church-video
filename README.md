# Screen Mirror

A Windows application that mirrors one display to two or more other displays, bypassing Windows' built-in 2-monitor duplication limit.

## How It Works

Windows natively only allows duplicating one display to **one** other display. This app works around that limitation by:

1. **Capturing** the source display's framebuffer using the [DXGI Desktop Duplication API](https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api) (~60fps, GPU-accelerated)
2. **Rendering** the captured frames as fullscreen borderless windows on each target display
3. Using a **reader-writer lock** so multiple target windows can paint concurrently without copying the bitmap

Latency is typically **5–15ms** (sub-frame), which is imperceptible for presentations, signage, and live video.

## Requirements

- **Windows 10** version 1903 or later (Windows 11 works too)
- **.NET 8.0 SDK** — [Download here](https://dotnet.microsoft.com/download/dotnet/8.0)
- **3+ monitors** connected to the PC

## Building

> **Note:** This project must be built and run on Windows. You can edit the source on Mac/Linux, but `dotnet build` requires a Windows machine for the WinForms and DXGI dependencies.

```bash
# Restore NuGet packages
dotnet restore

# Build
dotnet build

# Run
dotnet run --project src/ScreenMirror
```

### Publish a standalone .exe

```bash
dotnet publish src/ScreenMirror -c Release -r win-x64 --self-contained -o publish/
```

This creates a single-folder deployment in `publish/` that runs without .NET installed.

## Usage

1. Launch the app
2. **Source Display** — select the monitor you want to capture
3. **Mirror To** — check one or more target monitors
4. Click **Start Mirroring**
5. Fullscreen windows appear on each target showing the source display's content

### Stopping

- Press **ESC** on any mirror window, or
- **Alt+Tab** to the main window and click **Stop**

## Architecture

```
Program.cs                 → Entry point
├── UI/
│   ├── MainForm.cs        → Config UI: pick source + targets, start/stop
│   └── MirrorWindow.cs    → Fullscreen borderless Form, repaints at ~60fps
├── Core/
│   ├── DesktopDuplicator.cs → DXGI Desktop Duplication API wrapper
│   └── MirrorSession.cs    → Capture loop + frame distribution
└── Models/
    └── DisplayInfo.cs      → Display enumeration via DXGI + WinForms Screen
```

### Key Design Decisions

| Decision | Rationale |
|---|---|
| DXGI Desktop Duplication (not `BitBlt` or `PrintWindow`) | GPU-accelerated, captures the actual compositor output including video overlays |
| GDI+ Bitmap rendering (not D3D11 swap chains) | Simpler code, handles resolution scaling automatically, ~10ms latency is fine for non-gaming |
| `ReaderWriterLockSlim` for frame sharing | Multiple windows can paint the same bitmap concurrently without cloning (~8MB/frame saved per target) |
| Per-monitor DPI awareness | Ensures captured coordinates match physical pixels on high-DPI displays |

## Known Limitations

- **View-only mirrors** — mouse/keyboard input goes to the source display, not the mirrors
- **Not for fullscreen exclusive games** — DXGI duplication can't capture apps running in exclusive fullscreen mode (windowed/borderless fullscreen works fine)
- **Same GPU** — source and targets must be on the same GPU adapter (most common setup)
- **Remote desktop** — DXGI Desktop Duplication doesn't work over RDP sessions
- **UAC/lock screen** — secure desktop content (UAC prompts, lock screen) won't be captured

## Troubleshooting

| Problem | Solution |
|---|---|
| "Failed to start mirroring" | Make sure no other app (OBS, screen recorder) is using Desktop Duplication on the same output |
| Black screen on mirrors | Check that all monitors are on the same GPU. Hybrid GPU laptops may need configuration |
| Wrong resolution captured | The app uses per-monitor DPI awareness. If issues persist, try setting the app to "System (Enhanced)" DPI in compatibility settings |
| Crash on display settings change | The app automatically reinitializes when display settings change. If it still crashes, restart the app |

## Tech Stack

- **.NET 8.0** (WinForms for UI)
- **[Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows)** — modern .NET bindings for DirectX/DXGI
- **DXGI Desktop Duplication API** — Windows' built-in screen capture API

## License

MIT

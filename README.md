# DJOO DZ — Polaris Edition

> Console-to-PC compatibility launcher — run GTA VI on PC hardware.
> **Developed by Djoo Dz** · [github.com/djoo92](https://github.com/djoo92)

---

## Identity

**DJOO DZ** is an independent white-label project. Everything the user
sees — the launcher, the engine names (E1 / D2 / T3 / E1X), the branding,
the docs — is **DJOO DZ**.

## What is DJOO DZ?

DJOO DZ is a single, unified launcher that runs the game through the
**DJOO Engine Stack** — internal engines optimized for different hardware
tiers and stability levels. No external launchers, no third-party UIs —
just press **PLAY**.

---

## Engines (v0.6.0)

| Engine | Build            | Role                              |
|--------|------------------|-----------------------------------|
| E1     | v0.8.8 stable    | **Default** — proven world entry  |
| D2     | OldWolf          | Alternate D3D12 engine            |
| T3     | Joudzad / LMScenova (Vulkan) | Strongest on Polaris |
| E1X    | v0.8.9 experimental | Diagnostics / regression only  |

Switch engines from the HOME page — settings apply automatically.
E1X is marked in red: use it only for testing, it is a known-crash build.

---

## Graphics Presets (RX 580 8GB tuned)

All presets render at **1280×720** with FSR — the realistic ceiling for
Polaris-class GPUs:

- **FAST** — lowest workload · draw 45% · crowd/traffic 30% · stream 2304
- **BALANCED** — middle ground · draw 50% · crowd/traffic 35% · stream 2560
- **QUALITY** — higher detail · draw 75% · crowd/traffic 60%
- **POTATO** — most aggressive workload reduction · draw 35% · crowd/traffic 20% · stream 2048

The default is POTATO for the RX 580 2048SP / single-digit-FPS baseline. Raise
the preset only if frame pacing remains stable. Actual FPS and smoothness depend
on the full PC configuration, engine build, drivers, thermals and game scene;
the presets do not guarantee a specific FPS.

Frame generation (FSR 2x) is applied automatically when enabled.

---

## Requirements

- Windows 10/11 (64-bit)
- AMD RX 580 8GB (Polaris) — tested configuration
- 24 GB+ RAM recommended
- 100 GB+ free disk space for game files

---

## Installation

1. Extract the `DjooDz` folder anywhere.
2. Run `DjooDz.exe`.
3. Keep the game at `C:\GTA VI` (preferred) or `E:\GTA VI`; the launcher checks
   those locations and uses C: first so a moved SSD copy is preferred.
4. Pick an engine + preset, press **PLAY**.

> Engines ship inside the package (`engines\`). No downloads needed.

---

## Features

- **Live Session Monitor** — real-time FPS, VRAM usage, pipeline cache,
  hitch warnings
- **Performance guidance** — recommends a lower preset or storage/thermal checks when FPS stays critical; settings are not changed mid-session
- **VRAM governor** — warns when card memory exceeds safe headroom
- **Crash forensics** — every non-zero exit auto-saves a report to
  `%LOCALAPPDATA%\djoodz\crashes\<timestamp>-<engine>\` containing the
  exit code, crash signature, session log tail and engine settings
- **Frame-time stats** — `frametimes.csv` is parsed on exit; avg FPS,
  1% low and P99 are written to `%LOCALAPPDATA%\djoodz\benchmarks\`
- **env.override** — `%LOCALAPPDATA%\djoodz\env.override` accepts
  `KEY=VALUE` lines applied to the engine process at launch
  (empty value removes the variable)
- **OPTIMIZE** — one-click Windows performance tuning
- **Screen selector** — move the game window to a secondary display
- **Auto-cleanup** — engines are stripped of launcher baggage on install

---

## Build from source

Requires .NET Framework 4.x C# compiler (`csc`) — no SDK needed:

```powershell
.\build-wpf.ps1    # produces DjooDz.exe
```

`build-wpf.ps1` embeds `MainWindow.xaml`, `logo.png` and `djoodz.ico`
as resources and compiles `Launcher.cs` into a single `DjooDz.exe`.

---

## Support & Community

- 💳 **Donate / Support:** https://www.paypal.com/ncp/payment/H28FSQNP2EUA4 — *Pay what you can, every bit fuels the next update*
- **GitHub:**    https://github.com/djoo92
- **Facebook:**  https://facebook.com/DjooDz92
- **YouTube:**   https://youtube.com/@Djoo_Dz_93
- **TikTok:**    https://tiktok.com/@djoo_dzz
- **Discord:**   https://discord.gg/7wx3K4K4Z9
- **Kick:**      https://kick.com/djoo-dz
- **Telegram:**  https://t.me/Djoo_Dz_Live

---

## Legal

DJOO DZ is an independent launcher built for personal use with legally
owned game files. All engine components are distributed under their
respective open-source licenses — see `engines\` for license notices.

© Djoo Dz — All rights reserved.

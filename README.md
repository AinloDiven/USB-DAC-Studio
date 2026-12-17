# USB DAC Studio

[![Build & Release](https://github.com/AinloDiven/USB-DAC-Studio/actions/workflows/release.yml/badge.svg)](https://github.com/AinloDiven/USB-DAC-Studio/actions/workflows/release.yml)

Windows 11 Fluent Design (WinUI 3 style) control panel and standalone installer for USB Hi-Fi DACs, designed as a modern replacement for the legacy Savitech `BRAVO-HD` control panel while supporting extensible multi-vendor `.inf` USB Audio drivers.

## Download

Prebuilt binaries (`USB-DAC-Studio-Setup.exe` and portable `BravoHDACPLUI.exe`) are automatically compiled by GitHub Actions and published under [Releases](https://github.com/AinloDiven/USB-DAC-Studio/releases).

## Features

- **Real Hardware Probing (No Hardcoded Devices)**: Enumerates connected USB DACs via Windows Core Audio (WASAPI) and PnP Registry (`VID`/`PID`, driver provider/version), probing actual supported PCM bit depths and sample rates via `IAudioClient::IsFormatSupported`.
- **Direct Output Control**: Switches system shared-mode format (`IPolicyConfig::SetDeviceFormat`), adjusts endpoint volume/mute via `IAudioEndpointVolume`, and handles hot-plug (`WM_DEVICECHANGE`) even when started minimized to tray (`--minimized`).
- **BRAVO-HD ASIO Shared-Memory Bridge**: Reads live ASIO playback state (`PCM` / `DSD64`–`DSD512`, sample rate, bit depth, real latency) and writes preferred buffer size (`3–100 ms`) & bit depth (`16/24/32 bit`) directly to `BRAVO-HD_20130107` shared memory and `HKCU\Software\ASIO\BRAVO-HD`.
- **3-State Tray Indicator**: Minimalist DAC chip tray icon whose inner die shifts luminance-matched color by live playback state (idle / active PCM / High-Res ≥ 88.2 kHz or DSD).
- **Extensible `.inf` Driver Architecture**: Drop any Windows 11 HVCI/WHCP-compliant vendor `.inf` driver package into `dist\drivers\<vendor>\` — both the app and installer dynamically discover and manage them.
- **Standalone WinUI 3 Installer & Uninstaller**: Self-contained installer (`USB-DAC-Studio-Setup.exe`) with payload extraction, `pnputil` driver installation, 32/64-bit ASIO COM registration, optional shortcuts/autostart, and Windows Apps & Features uninstaller integration.

## Build Requirements

No Visual Studio installation is required. It builds directly with the built-in Windows `.NET Framework 4.8` `MSBuild.exe` (x64, pure C# 5).

1. *(Optional)* Place your vendor-supplied WHCP driver package under `dist\drivers\<vendor>\` and ASIO DLLs under `dist\asio\x64\` and `dist\asio\x86\` (see the `README.txt` inside each folder).
2. Run the build script in PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-setup.ps1
```

Outputs:
- Portable app: `dist\BravoHDACPLUI.exe`
- Standalone setup/uninstaller: `release\USB-DAC-Studio-Setup.exe`

> **Note on executable name & window title**: The output binary is named `BravoHDACPLUI.exe` and the window title is `"BRAVO-HD Audio Control Panel"` intentionally so `BravoHDASIOW.dll` (`IASIO::controlPanel()`) can launch and focus this control panel directly from DAWs and music players (e.g. foobar2000, MusicBee).

## Third-Party Components

- The application UI, hardware probing engine, installer, and build scripts are licensed under the [MIT License](LICENSE).
- Pre-packaged WHCP-signed Savitech USB Audio 2.0 driver (`dist/drivers/savitech-whcp/`) and user-mode ASIO components (`dist/asio/`) remain the property of Savitech Corp. and are bundled for convenience with Windows 11 Memory Integrity (HVCI) compatibility.

## License

[MIT](LICENSE)

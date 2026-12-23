# sts2-ios

[简体中文](README.md) | English

A native iOS porting toolchain and mobile landscape UI adaptation for Slay the Spire 2 (macOS Steam edition, Godot 4.5.1 + .NET 9).

This repository contains only the build scripts, IL static weaver, mobile UI adaptation layer, and manual Steam Cloud sync module. **No game binaries, assets, or proprietary third-party libraries are included.**

## Screenshots

| Home (iPhone) | Combat |
| :---: | :---: |
| ![Home](docs/images/home.jpg) | ![Combat](docs/images/combat.jpg) |
| Map & Legend | Card Inspection |
| ![Map](docs/images/map.jpg) | ![Card Inspection](docs/images/card-inspect.jpg) |
| Manual Steam Cloud Sync | Video Settings & 6-Step UI Scale |
| ![Cloud Sync](docs/images/cloud-sync.jpg) | ![Video Settings](docs/images/settings-video.jpg) |
| General Settings & Tooltip Avoidance | Input Settings |
| ![General Settings](docs/images/settings-general.jpg) | ![Input Settings](docs/images/settings-input.jpg) |

## Key Features

- **Native ARM64 Execution**: Statically weaves mobile patches into your local Steam `sts2.dll` and compiles it to an iOS ARM64 `sts2.dylib` via .NET 9 NativeAOT.
- **Mobile Asset Repackaging**: Transcodes desktop S3TC / BPTC textures to ASTC (with SHA-256 caching and PSNR fallback), recompresses `.fontdata` with zstd, deduplicates PCK entries, and strips desktop-only debug files.
- **Clean Landscape Experience**: Full-screen edge-to-edge rendering at the device's physical aspect ratio with a single unified viewport transform (six UI scale levels: 77% / 85% / 92% / 100% / 108% / 115%). Safe-area insets shift interactive controls only, preserving native art and interaction while adding Quick Restart to the pause menu.
- **Performance & iOS Integration**: Supports `increased-memory-limit`, thermal-aware frame capping (60 / 40 / 30 FPS), rolling frame-time CSV logging, and Objective-C++ bottom edge gesture deferral to prevent accidental home swipes.
- **Manual Steam Cloud Sync**: Built-in side-by-side 3-slot comparison on the home screen with drag-to-pair, single/multi-select directional sync, automatic pre-download backup, and live reload without background network activity.

## Repository Structure

| Path | Description |
| :--- | :--- |
| `src/STS2Weaver` | IL static assembly weaver |
| `src/STS2MobileIos` | Platform, lifecycle, scaling, frame policy, and sync menu patches |
| `src/PhoneUI` | Landscape safe area, touch scrolling, dropdowns, tooltip avoidance, and layout adaptation |
| `src/SteamCloud` | Steam Cloud sync client and in-memory offline test suite |
| `tests/PhoneLayout` | Offline layout boundary assertions across device sizes and all 6 scale steps |
| `tools/` | PCK inspection/repacking (ASTC / zstd), Mach-O `@rpath` verification, and Steam login pairing |
| `ios-export/` | NativeAOT export project, incremental build, and atomic staging IPA packaging scripts |
| `docs/` | Build verification, third-party library instructions, AOT export contract, and renewal notes |

## Quick Start

### 1. Prerequisites

- macOS with Xcode
- .NET 9 SDK
- Godot 4.5.1 Mono edition and matching iOS export templates
- Legitimate local Steam installation of Slay the Spire 2
- Spine 4.2 and FMOD 2.03 iOS libraries (see [docs/THIRD_PARTY_LIBS.md](docs/THIRD_PARTY_LIBS.md))
- Python 3.14+ (for zstd `.fontdata` recompression)

### 2. Local Configuration

```bash
cp ios-export/config.example.sh ios-export/config.sh
```

Fill in your own Team ID, Bundle ID, Device UDID, and local paths (`ios-export/config.sh` is gitignored).

### 3. Build & Package

```bash
# Initial Godot iOS export (generates Xcode project and base PCK)
bash ios-export/build-ios.sh

# Incremental NativeAOT rebuild and atomic IPA packaging (outputs ../STS2.ipa)
bash ios-export/publish-native.sh
bash ios-export/package-native.sh
```

See [docs/IOS_NATIVE.md](docs/IOS_NATIVE.md) for detailed build, Steam pairing, and regression checklists.

### 4. Offline Tests

```bash
dotnet run --project tests/PhoneLayout -c Release
dotnet run --project src/SteamCloud/tests -c Release
```

## Acknowledgements

- Native export and weaving framework based on [jhaizhou-ops/sts2-ios](https://github.com/jhaizhou-ops/sts2-ios)
- Mobile safe area, touch scrolling, and ASTC transcoding scripts inspired by [MikeMikerson/sts2-ios-launcher-public](https://github.com/MikeMikerson/sts2-ios-launcher-public)
- Steam Cloud sync and offline test harness adapted from [seungwoo-ji-03/StS2-iOS-Launcher](https://github.com/seungwoo-ji-03/StS2-iOS-Launcher)

# sts2-ios

简体中文 | [English](README_EN.md)

将本地正版 macOS 版《杀戮尖塔 2》（Slay the Spire 2，Godot 4.5.1 + .NET 9）原生移植至 iPhone 的构建工具链与移动端适配工程。

本仓库仅包含构建脚本、静态织入工具、移动端 UI 适配层与手动云存档模块，**不含任何游戏本体、资源包或第三方专有二进制**。

## 界面预览

| 首页（iPhone 真机） | 战斗界面 |
| :---: | :---: |
| ![首页](docs/images/home.jpg) | ![战斗界面](docs/images/combat.jpg) |
| 地图与图例 | 卡牌详情 |
| ![地图与图例](docs/images/map.jpg) | ![卡牌详情](docs/images/card-inspect.jpg) |
| Steam 手动云存档比对 | 视频设置与六档界面缩放 |
| ![Steam 手动云存档](docs/images/cloud-sync.jpg) | ![视频设置](docs/images/settings-video.jpg) |
| 游戏设置与提示避让 | 操作设置 |
| ![游戏设置](docs/images/settings-general.jpg) | ![操作设置](docs/images/settings-input.jpg) |

## 核心特性

- **原生 ARM64 执行**：基于 IL 静态织入与 .NET 9 NativeAOT，直接由本地正版 `sts2.dll` 编出 iOS ARM64 `sts2.dylib`。
- **移动端资源重编**：将桌面 S3TC / BPTC 纹理批量转码为 ASTC（带 SHA-256 缓存与 PSNR 质量兜底），`.fontdata` 使用 zstd 重压，PCK 实体按内容去重并剔除桌面调试残留。
- **纯净横屏体验**：按设备横屏物理宽高比 0 黑边铺满，单一窗口等比缩放（六档：77% / 85% / 92% / 100% / 108% / 115%），安全区仅向内推移交互控件；保留原生画风与交互，仅在暂停菜单提供「快速重开」。
- **性能与系统适配**：支持 `increased-memory-limit`、iOS 热状态动态限帧（60 / 40 / 30 FPS）、帧时间 CSV 采样，以及 Objective-C++ 延迟底部边缘手势防误触。
- **手动 Steam 云存档同步**：首页内置三槽位并排比对与拖拽配对界面，支持单选/多选按方向手动同步，不自动后台联网，下载前自动备份并支持热刷新。

## 目录结构

| 目录 / 文件 | 说明 |
| :--- | :--- |
| `src/STS2Weaver` | IL 静态织入工具 |
| `src/STS2MobileIos` | 平台、生命周期、缩放、帧率策略与同步入口补丁 |
| `src/PhoneUI` | 横屏安全区、触控滚动、下拉框、提示避让与界面布局适配 |
| `src/SteamCloud` | Steam 云存档客户端与离线模拟测试 |
| `tests/PhoneLayout` | 多机型分辨率 × 六档缩放的离线布局边界断言测试 |
| `tools/` | PCK 读写与重编（ASTC / zstd）、Mach-O `@rpath` 校验、Steam 登录配对工具 |
| `ios-export/` | NativeAOT 导出工程、增量构建与临时目录原子打包脚本 |
| `docs/` | 构建验收、第三方库指引、AOT 导出契约与续签说明 |

## 快速开始

### 1. 准备依赖

- macOS + Xcode
- .NET 9 SDK
- Godot 4.5.1 Mono 版及对应 iOS 导出模板
- 本地 Steam 正版《杀戮尖塔 2》
- Spine 4.2 / FMOD 2.03 iOS 库（官方获取方式见 [docs/THIRD_PARTY_LIBS.md](docs/THIRD_PARTY_LIBS.md)）
- Python 3.14+（用于 `.fontdata` zstd 重压）

### 2. 初始化本地配置

```bash
cp ios-export/config.example.sh ios-export/config.sh
```

按注释填入自己的 Team ID、Bundle ID、设备 UDID 与本地路径（`ios-export/config.sh` 已忽略，不会入库）。

### 3. 首次基础导出与增量出包

```bash
# 首次基础导出（生成 Xcode 工程与基础 PCK）
bash ios-export/build-ios.sh

# 日常增量构建与原子打包（输出 ../STS2.ipa）
bash ios-export/publish-native.sh
bash ios-export/package-native.sh
```

更多构建细节、Steam 配对与验收清单见 [docs/IOS_NATIVE.md](docs/IOS_NATIVE.md)。

### 4. 运行离线测试

```bash
dotnet run --project tests/PhoneLayout -c Release
dotnet run --project src/SteamCloud/tests -c Release
```

## 开源致谢

- 原生导出与织入框架参考自 [jhaizhou-ops/sts2-ios](https://github.com/jhaizhou-ops/sts2-ios)
- 移动端安全区、触控滚动与 ASTC 转换脚本参考自 [MikeMikerson/sts2-ios-launcher-public](https://github.com/MikeMikerson/sts2-ios-launcher-public)
- 云存档同步与离线测试模块参考自 [seungwoo-ji-03/StS2-iOS-Launcher](https://github.com/seungwoo-ji-03/StS2-iOS-Launcher)

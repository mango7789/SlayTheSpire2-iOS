# AGENTS.md

本仓库为《杀戮尖塔 2》Godot（.NET 9 + NativeAOT）macOS → iOS 个人原生移植工程。

## 操作红线

1. **零版权资产入库**：仅使用用户本机正版 Steam 游戏文件，绝不提交任何 `*.dll`、`*.pck`、`*.ipa`、第三方专有库（FMOD / Spine）或反编译产物。
2. **零个人隐私入库**：个人签名、Team ID、UDID 仅保存在 `ios-export/config.sh`（已被 `.gitignore` 忽略）；文档中不得写入本机绝对路径。
3. **装机严禁 `uninstall`**：必须使用同 Bundle ID 覆盖安装，装机前后双次校验手机存档哈希，防止清空沙盒进度。

## 开发与验证流程

1. 修改 `src/STS2MobileIos`、`src/PhoneUI` 或 `src/SteamCloud` 后，先跑离线单测：
   ```bash
   dotnet run --project tests/PhoneLayout -c Release
   dotnet run --project src/SteamCloud/tests -c Release
   ```
2. 增量织入与 NativeAOT 发布：
   ```bash
   bash ios-export/publish-native.sh
   ```
3. 临时目录原子打包与 Mach-O / ZIP 完整性校验：
   ```bash
   bash ios-export/package-native.sh
   ```
4. 完整构建、存档同步与回归验收项见 [docs/IOS_NATIVE.md](docs/IOS_NATIVE.md)；第三方库版本要求见 [docs/THIRD_PARTY_LIBS.md](docs/THIRD_PARTY_LIBS.md)。

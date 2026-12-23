#!/bin/bash
# Incremental rebuild using the configured game's dependencies and exported engine.
set -euo pipefail
cd "$(dirname "$0")"
source config.sh
export DOTNET_ROOT="$STS2_DOTNET_ROOT" PATH="$STS2_DOTNET_ROOT:$PATH"
test -d prebuilt/deps
test -f build/StS2.pck
mkdir -p .work
work="$PWD/.work"
root="$(cd .. && pwd)"
dotnet build "$root/src/STS2MobileIos" -c Release -o "$work/mobilepatch-out" >"$work/native-patch.log" 2>&1
dotnet run --project "$root/src/STS2Weaver" -c Release -- \
  "$STS2_GAME_APP/data_sts2_macos_arm64/sts2.dll" "$work/mobilepatch-out/STS2MobileIos.dll" \
  "$root/src/STS2MobileIos/manifest.json" "$work/sts2-woven.dll" >"$work/native-weave.log" 2>&1
grep -q '完成' "$work/native-weave.log"
if grep -qE '\[FAIL\]|CardAdvisor|SnapshotPatch|TimeScalePatch|ShaderWarmupPatch' "$work/native-weave.log"; then exit 1; fi
grep -q 'RestartOnlyPostfix' "$work/native-weave.log"
cp "$work/sts2-woven.dll" prebuilt/sts2.dll
cp "$work/mobilepatch-out/"{STS2MobileIos,SteamCloud,Google.Protobuf,PhoneUI}.dll prebuilt/deps/
dotnet publish sts2.csproj -c ExportRelease -r ios-arm64 -p:GodotTargetPlatform=ios --self-contained >"$work/native-publish.log" 2>&1
lib=.godot/mono/temp/bin/ExportRelease/ios-arm64/publish/sts2.dylib
file "$lib" | grep arm64
test "$lib" -nt "$work/sts2-woven.dll"

#!/bin/bash
# Reuse a verified desktop export from build-ios.sh. All changes to the generated
# Xcode target stay in a private, disposable staging tree.
set -euo pipefail
cd "$(dirname "$0")"
source config.sh
export PYTHONDONTWRITEBYTECODE=1
output="$(cd ../.. && pwd -P)/STS2.ipa"
if [[ "${1:-$output}" != "$output" || $# -gt 2 || -L "$output" || -d "$output" ]]; then
  echo "唯一输出路径为 $output" >&2
  exit 2
fi
stage=$(mktemp -d /tmp/ios-package.XXXXXX)
trap 'rm -rf "$stage"' EXIT
lib="$PWD/.godot/mono/temp/bin/ExportRelease/ios-arm64/publish/sts2.dylib"
test "$lib" -nt "$PWD/.work/sts2-woven.dll"
pack="${2:-$stage/mobile.pck}"
if [ -z "${2:-}" ]; then
  python3 ../tools/mobile_pack.py build/StS2.pck "$pack" .work/astc "$STS2_GODOT_BIN"
fi
mkdir "$stage/Xcode" "$stage/Payload"
cp -cR build/{StS2,StS2.xcodeproj,StS2.xcframework,MoltenVK.xcframework,PrivacyInfo.xcprivacy} "$stage/Xcode/"
cp -c "$pack" "$stage/Xcode/StS2.pck"
target="$stage/Xcode/StS2"
framework_lib="$target/dylibs/ExportRelease/sts2_aot.xcframework/ios-arm64/sts2.framework/sts2"
cp "$lib" "$framework_lib"
# ILC produces @rpath/sts2.dylib. Xcode records this ID at link time.
xcrun install_name_tool -id '@rpath/sts2.framework/sts2' "$framework_lib"
cat phone.mm >>"$target/dummy.cpp"
sed -i '' 's/sourcecode.cpp.cpp; path = dummy.cpp/sourcecode.cpp.objcpp; path = dummy.cpp/' "$stage/Xcode/StS2.xcodeproj/project.pbxproj"
version=$(python3 -c 'import json,sys;print(json.load(open(sys.argv[1]))["version"].lstrip("v"))' "$STS2_GAME_APP/release_info.json")
python3 - "$target/StS2-Info.plist" <<'PY'
import sys,plistlib
name=sys.argv[1]
with open(name,'rb') as src: p=plistlib.load(src)
p['CADisableMinimumFrameDurationOnPhone']=False
for key in ('NSMicrophoneUsageDescription','NSCameraUsageDescription','NSPhotoLibraryUsageDescription'):
    if not p.get(key): p.pop(key,None)
for key in ['UISupportedInterfaceOrientations','UISupportedInterfaceOrientations~ipad']:
    p[key]=['UIInterfaceOrientationLandscapeLeft','UIInterfaceOrientationLandscapeRight']
with open(name,'wb') as dst: plistlib.dump(p,dst)
PY
xcodebuild -project "$stage/Xcode/StS2.xcodeproj" -scheme StS2 -configuration Release \
 -destination 'generic/platform=iOS' -derivedDataPath "$stage/Derived" \
 CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO ARCHS=arm64 ONLY_ACTIVE_ARCH=YES \
 PRODUCT_BUNDLE_IDENTIFIER="$STS2_BUNDLE_ID" MARKETING_VERSION="$version" \
 CURRENT_PROJECT_VERSION=14 STRIP_INSTALLED_PRODUCT=YES build >.work/native-xcode.log 2>&1
app="$stage/Payload/StS2.app"
cp -cR "$stage/Derived/Build/Products/Release-iphoneos/StS2.app" "$app"
cmp "$pack" "$app/StS2.pck"
cmp "$framework_lib" "$app/Frameworks/sts2.framework/sts2"
python3 ../tools/check_ios_links.py "$app"
cp "$STS2_GAME_APP/release_info.json" "$app/release_info.json"
cat ../src/PhoneUI/LICENSE ../src/SteamCloud/LICENSE ../tools/astc/LICENSE >"$app/ThirdPartyNotices.txt"
for exe in "$app/StS2" "$app/Frameworks/sts2.framework/sts2"; do
  test "$(xcrun lipo -archs "$exe")" = arm64
done
if [[ -n "${REUSE_PACK_FROM:-}" ]]; then
  python3 - "$REUSE_PACK_FROM" "$pack" <<'PYTHON'
import hashlib,sys,zipfile
with zipfile.ZipFile(sys.argv[1]) as archive, archive.open('Payload/StS2.app/StS2.pck') as previous, open(sys.argv[2],'rb') as current:
    if hashlib.file_digest(previous,'sha256').digest() != hashlib.file_digest(current,'sha256').digest():
        raise SystemExit('resource pack differs')
PYTHON
  zip -q "$REUSE_PACK_FROM" --copy Payload/StS2.app/StS2.pck --out "$stage/STS2.ipa"
  (cd "$stage" && /usr/bin/zip -q -X -9 -r STS2.ipa Payload -x 'Payload/StS2.app/StS2.pck' '*/.DS_Store')
else
(cd "$stage" && /usr/bin/zip -q -X -9 -r STS2.ipa Payload -x '*/.DS_Store' '*/.git/*' '*/__MACOSX/*' '*/.work/*')
fi
unzip -tq "$stage/STS2.ipa"
# Keep the previous build intact until the staged package passes verification.
python3 - "$stage/STS2.ipa" "$output" <<'PY'
import os, sys
os.replace(sys.argv[1], sys.argv[2])
PY
shasum -a 256 "$output"

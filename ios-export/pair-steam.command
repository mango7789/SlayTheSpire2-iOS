#!/bin/bash
# USB provisioning only. Creates a short-lived local QR and copies a completed
# Steam Guard authorization to the app's private Library, outside the IPA.
set -euo pipefail
cd "$(dirname "$0")"
source config.sh
export DOTNET_ROOT="$STS2_DOTNET_ROOT" PATH="$STS2_DOTNET_ROOT:$PATH"
umask 077
stage=$(mktemp -d /tmp/sts2-pair.XXXXXX)
trap 'rm -rf "$stage"' EXIT
case "${1:-import}" in
    import) mode=0;;
    manual|two-way) mode=1;;
    *) echo '可选模式为 import 或 manual'; exit 2;;
esac
xcrun devicectl list devices --json-output "$stage/devices" >/dev/null
device=$(python3 - "$stage/devices" <<'PY'
import sys,json
devices=[d['identifier'] for d in json.load(open(sys.argv[1]))['result']['devices']
         if d['hardwareProperties'].get('productType','').startswith('iPhone') and d['connectionProperties'].get('pairingState')=='paired']
if len(devices)!=1: sys.exit('请只连接一台已配对的 iPhone')
print(devices[0])
PY
)
xcrun devicectl device info apps --device "$device" --json-output "$stage/apps" >/dev/null
bundle=$(python3 - "$stage/apps" "$STS2_BUNDLE_ID" <<'PY'
import sys,json
apps=[a for a in json.load(open(sys.argv[1]))['result']['apps']
    if (a['bundleIdentifier']==sys.argv[2] or a['bundleIdentifier'].startswith(sys.argv[2]+'.')) and a.get('version')=='0.111.1']
if len(apps)!=1: sys.exit('未找到唯一的新版游戏')
build=str(apps[0].get('bundleVersion',''))
if not build.isdecimal() or int(build)<7: sys.exit('请先安装 b7 或更新版本，旧版会自动同步')
print(apps[0]['bundleIdentifier'])
PY
)
# Read twice before provisioning. Do not pair if a save changed during the copy.
for copy in default verify; do
    xcrun devicectl device copy from --device "$device" --domain-type appDataContainer \
        --domain-identifier "$bundle" --source Documents/default --destination "$stage/$copy" >/dev/null
done
python3 - "$stage" "$PWD/../../save_backups" <<'PY'
import datetime, hashlib, json, pathlib, shutil, sys
stage, root = map(pathlib.Path, sys.argv[1:])
def hashes(path):
    return {str(p.relative_to(path)):hashlib.sha256(p.read_bytes()).hexdigest()
            for p in path.rglob('*') if p.is_file() and not p.is_symlink()}
files = hashes(stage / "default")
if not files or files != hashes(stage / "verify"):
    sys.exit('备份不一致，请退出游戏再配对')
root.mkdir(mode=0o700, parents=True, exist_ok=True)
out = root / datetime.datetime.now().strftime('ios-%Y%m%d-%H%M%S')
out.mkdir(mode=0o700)
shutil.copytree(stage / "default", out / "default", symlinks=True)
if files != hashes(out / "default"): sys.exit('备份校验失败，已停止配对')
(out / 'sha256.json').write_text(json.dumps(files, indent=2))
print('已校验手机存档备份', out.resolve())
PY
# A fresh install may have no Application Support directory. Merge just the
# pairing files into the existing Library without removing any other files.
sync="$stage/Library/Application Support/SteamSync"
mkdir -p "$sync"
dotnet run --project ../tools/SteamLogin -c Release -- "$stage" > "$stage/qr.log" 2>&1 || { echo 'Steam 授权未完成'; exit 1; }
mv "$stage/steam_token.json" "$sync/"
printf '%s' "$mode" >"$sync/two-way"
xcrun devicectl device copy to --device "$device" --domain-type appDataContainer \
    --domain-identifier "$bundle" --source "$stage/Library" --destination Library --remove-existing-content false >/dev/null
xcrun devicectl device info files --device "$device" --domain-type appDataContainer \
    --domain-identifier "$bundle" --subdirectory Library >"$stage/installed"
grep -q '^Application Support/SteamSync/steam_token.json[[:space:]]' "$stage/installed"
grep -q '^Application Support/SteamSync/two-way[[:space:]]' "$stage/installed"
echo 'Steam 已配对，请在游戏首页选择「存档同步」'

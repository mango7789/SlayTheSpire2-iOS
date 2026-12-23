"""Check every embedded iOS @rpath reference against the final app, before signing."""
import plistlib
import subprocess
import sys
from pathlib import Path

def run(*args):
    return subprocess.check_output(args,text=True).strip()

def check(app):
    with (app/'Info.plist').open('rb') as f:
        binary=app/plistlib.load(f)['CFBundleExecutable']
    frameworks=app/'Frameworks'
    if '@executable_path/Frameworks' not in run('otool','-l',binary):
        raise ValueError('Missing Frameworks search path')
    binaries=[binary]+[d/d.stem for d in frameworks.glob('*.framework')]
    count=0
    for exe in binaries:
        if run('lipo','-archs',exe) != 'arm64': raise ValueError(f'Unexpected architecture: {exe}')
        if exe!=binary:
            actual=run('otool','-D',exe).splitlines()[-1]
            expected='@rpath/'+str(exe.relative_to(frameworks))
            if actual!=expected: raise ValueError(f'{actual}, expected {expected}')
        for line in run('otool','-L',exe).splitlines()[1:]:
            name=line.strip().split(' (compatibility')[0]
            if name.startswith(('/System/Library/','/usr/lib/')): continue
            if not name.startswith('@rpath/') or not (frameworks/name[7:]).is_file():
                raise ValueError(f'Unresolved dependency {exe.name} -> {name}')
            count+=1
    print('arm64 binaries',len(binaries),'resolved local load commands',count)

if __name__=='__main__':
    check(Path(sys.argv[1]))

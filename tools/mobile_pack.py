"""Build a private iOS pack from the existing script-patched PCK. Never edits the source."""
import argparse, hashlib, json, re, struct, subprocess, tempfile
from rscc import reblock
from pathlib import Path
from pck_ls import read_dir

REMAP = re.compile(rb'^path\.(?:s3tc|bptc)="res://(\.godot/imported/[^"\n]+)\.(s3tc|bptc)\.ctex"\r?$',re.M)
WORKER = Path(__file__).resolve().parent/'astc'
def read(f, e):
    off, size, flags = e
    if flags: raise ValueError("unsupported file flags")
    f.seek(off)
    data = f.read(size)
    if len(data) != size: raise ValueError('truncated pack')
    return data

def encode(f, entries, cache, godot):
    cache.mkdir(exist_ok=True, parents=True)
    jobs, remaps = {}, {}
    for key,entry in entries.items():
        if not key.endswith('.import'): continue
        data = read(f,entry)
        match = REMAP.search(data)
        if not match: continue
        stem,variant = (part.decode() for part in match.groups())
        old = f'{stem}.{variant}.ctex'
        new = stem+'.astc.ctex'
        assert old in entries and new not in entries and len(REMAP.findall(data))==1
        source = read(f,entries[old])
        digest = hashlib.sha256(source).hexdigest()
        dest = cache/(digest+'.ctex')
        report = cache/(digest+'.json')
        if not report.exists() or not dest.exists():
            jobs[digest] = (old,dest)
        remaps[key] = (old,new,dest,report,REMAP.sub(f'path.astc="res://{new}"'.encode(),data))
    print('remaps',len(remaps),'uncached',len(jobs),flush=True)
    if jobs:
        with tempfile.TemporaryDirectory(dir='/tmp') as work:
            tmp = Path(work)
            tasks=[]
            for digest,(old,dest) in jobs.items():
                src = tmp/digest
                src.write_bytes(read(f,entries[old]))
                tasks.append(dict(source=str(src),output=str(dest)))
            processes=[]
            for i in range(2):
                todo,log=tmp/f'jobs{i}.json',tmp/f'results{i}.jsonl'
                todo.write_text(json.dumps(tasks[i::2]))
                processes.append((subprocess.Popen([godot,'--headless','--path',str(WORKER),'-s','res://transcode.gd','--',str(todo),str(log)]),log))
            for proc,log in processes:
                proc.wait()
                for line in log.read_text().splitlines():
                    result=json.loads(line)
                    digest=Path(result.pop('source')).name
                    if 'error' in result:
                        print('fallback',result);continue
                    result['sha256']=hashlib.sha256(jobs[digest][1].read_bytes()).hexdigest()
                    (cache/(digest+'.json')).write_text(json.dumps(result))
    return remaps

def mobile_settings(blob):
    # Preserve every unrelated encoded Variant, including feature overrides.
    assert blob[:4] == b'ECFG'
    data, pos = {}, 8
    for _ in range(struct.unpack_from('<I',blob,4)[0]):
        pair=[]
        for i in range(2):
            size=struct.unpack_from('<I',blob,pos)[0]
            pos+=4
            pair.append(blob[pos:pos+size])
            pos+=size
        data[pair[0].decode()]=pair[1]
    assert pos==len(blob)
    data={k:v for k,v in data.items() if not k.startswith(('sentry/', 'autoload/Sentry', 'xutoload/Sentry'))
          and k != 'application/config/windows_native_icon'}
    for key in ('application/run/flush_stdout_on_print','debug/settings/gdscript/always_track_call_stacks',
                'debug/settings/stdout/verbose_stdout','debug/file_logging/enable_file_logging',
                'debug/file_logging/enable_file_logging.ios'):
        data[key]=struct.pack('<II',1,0)
    for key,val in [('application/run/max_fps',60),('display/window/handheld/orientation',4)]:
        data[key]=struct.pack('<II',2,val)
    for key,val in [('rendering/renderer/rendering_method.ios',b'mobile'),
                    ('display/window/stretch/aspect',b'keep'),('display/window/stretch/mode',b'viewport')]:
        data[key]=struct.pack('<II',4,len(val))+val+b'\0'*(-len(val)%4)
    return b'ECFG'+struct.pack('<I',len(data))+b''.join(
        struct.pack('<I',len(part))+part for k,v in data.items() for part in (k.encode(),v))

def build(src,dst,cache,godot):
    assert src.resolve()!=dst.resolve()
    with src.open('rb') as f:
        entries={k:(o,s,b) for k,o,s,b in read_dir(f)}
        remaps=encode(f,entries,cache.resolve(),godot)
        if not remaps: raise ValueError('No desktop texture remaps')
        edits={'project.binary':('project.binary',mobile_settings(read(f,entries['project.binary'])))}
        kept=[]
        for key,(old,new,dest,report,remap) in remaps.items():
            result=json.loads(report.read_text())
            if result['psnr'] is not None and result['psnr'] < 40:
                kept.append(old)
                continue
            if hashlib.sha256(dest.read_bytes()).hexdigest()!=result['sha256']:
                raise ValueError('invalid cached texture')
            edits[old]=(new,dest)
            edits[key]=(key,remap)
        # Keep game events, all languages, FMOD desktop banks and all dynamically
        # referenced scripts. The virtual paths of identical resources also remain.
        drop={k for k in entries if k.startswith(('addons/sentry/', 'SlayTheSpire2.app/',
             'RiderTestRunner/', 'steam/Steamworks.Net/')) or k in
             {'packages.lock.json','images/icon.ico','localization/README.md'}}
        for k in tuple(drop):
            if not k.endswith('.import'): continue
            for resource in re.findall(rb'res://(\.godot/imported/[^"\n]+)',read(f,entries[k])):
                if resource.decode() in entries: drop.add(resource.decode())
        print('excluded',len(drop),'bytes',sum(entries[k][1] for k in drop),flush=True)
        entries={k:v for k,v in entries.items() if k not in drop}
        f.seek(0)
        header=f.read(40)
        assert struct.unpack_from('<I',header,4)[0]==3 and struct.unpack_from('<I',header,20)[0]==2
        base=struct.unpack_from('<Q',header,24)[0]
        f.seek(0)
        directory=bytearray(struct.pack('<I',len(entries)))
        offsets = {}
        duplicates = font_delta = 0
        with dst.open('wb') as out:
            out.write(f.read(base))
            for key,entry in entries.items():
                if key in edits:
                    name,value=edits[key]
                    content=value.read_bytes() if isinstance(value,Path) else value
                else:
                    name,content=key,read(f,entry)
                if name.endswith('.fontdata'):
                    old_size=len(content)
                    content=reblock(content)
                    font_delta+=old_size-len(content)
                name=name.encode()
                name+=b'\0'*(-len(name)%4)
                out.write(b'\0'*(-out.tell()%16))
                directory+=struct.pack('<I',len(name))+name
                digest=hashlib.sha256(content).digest()
                if digest not in offsets:
                    offsets[digest]=out.tell()-base
                    out.write(content)
                else:
                    duplicates+=len(content)
                directory+=struct.pack('<QQ16sI',offsets[digest],len(content),hashlib.md5(content).digest(),0)
            out.write(b'\0'*(-out.tell()%16))
            start=out.tell()
            out.write(directory)
            out.seek(32)
            out.write(struct.pack('<Q',start))
        print('dedup bytes',duplicates,'fonts saved',font_delta)
        print('converted',len(remaps)-len(kept),'kept',len(kept),'pack bytes',dst.stat().st_size)
        with dst.open('rb') as check:
            index={k:(o,s,b) for k,o,s,b in read_dir(check)}
            assert len(index)==len(entries) and 'project.binary' in index
            for key,(old,new,*_) in remaps.items():
                assert (old in index) != (new in index)
                assert (new if new in index else old).encode() in read(check,index[key])
            assert sum(k.endswith('.cs') for k in index)>=600

if __name__=='__main__':
    p=argparse.ArgumentParser()
    for arg in ('src','dst','cache','godot'): p.add_argument(arg,type=Path)
    build(**vars(p.parse_args()))

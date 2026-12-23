"""Losslessly reblock the game's Godot 4.5 RSCC Zstandard font resources."""
import struct
from compression import zstd

def decode(data):
    mode, block, size = struct.unpack_from('<III',data,4)
    assert data[:4] == data[-4:] == b'RSCC' and mode == 2 and block
    count = size // block + 1
    sizes = struct.unpack_from(f'<{count}I',data,16)
    offset = 16 + count * 4
    out = bytearray()
    for length in sizes:
        out.extend(zstd.decompress(data[offset:offset+length]))
        offset += length
    assert offset + 4 == len(data) and len(out) == size
    return out

def reblock(data):
    if data[:8]!=b'RSCC\x02\0\0\0': return data
    raw = decode(data)
    block = 256 * 1024
    chunks = [zstd.compress(raw[i:i+block],level=12) for i in range(0,len(raw)+1,block)]
    result = (b'RSCC'+struct.pack('<III',2,block,len(raw))+
              struct.pack(f'<{len(chunks)}I',*map(len,chunks))+b''.join(chunks)+b'RSCC')
    if decode(result)!=raw: raise ValueError('font round trip failed')
    return result if len(result)<len(data) else data

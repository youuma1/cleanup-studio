"""Attribute actual ZIP bytes to ranges from LiteLayout.ps1 (PowerShell 7)."""
import argparse
from collections import defaultdict
import json
import os
from pathlib import Path
import struct
import subprocess
import zipfile
import zlib


def audit(archive, executable):
    layout = Path(__file__).with_name('LiteLayout.ps1')
    parts = json.loads(subprocess.check_output(
        ['pwsh', '-NoProfile', '-Command',
         '& $env:LITE_LAYOUT $env:LITE_EXE | ConvertTo-Json -Compress'],
        env={**os.environ, 'LITE_LAYOUT': str(layout), 'LITE_EXE': str(executable)}))
    raw = archive.read_bytes()
    with zipfile.ZipFile(archive) as package:
        info = package.getinfo('Cleanup Studio.exe')
        assert info.compress_type == zipfile.ZIP_DEFLATED
        binary = package.read(info)
        assert binary == executable.read_bytes()
    start = info.header_offset + 30 + sum(struct.unpack_from('<HH', raw, info.header_offset + 26))
    stream = raw[start:start + info.compress_size]
    bounds = {0, len(binary)}
    for part in parts:
        bounds.update([part['Offset'], part['Offset'] + part['Size']])
    counts = defaultdict(lambda: [0, 0])
    decoder = zlib.decompressobj(-15)
    bounds = sorted(bounds)
    for a, end in zip(bounds, bounds[1:]):
        name = 'host, config and padding'
        for part in parts:  # resources follow the containing assembly
            if part['Offset'] <= a < part['Offset'] + part['Size']:
                name = part['Name']
        if name.startswith('locale.'):
            name = 'locales'
        elif name.endswith('Loader.dll'):
            name = 'loaders'
        elif name.startswith(('Microsoft.', 'System.')):
            name = 'managed dependencies'
        elif name.endswith('.json'):
            name = 'host, config and padding'
        # Charge a shared DEFLATE byte to the first range that consumes it.
        chunk = decoder.decompress(stream, end - a)
        assert chunk == binary[a:end]
        counts[name][0] += len(chunk)
        counts[name][1] += len(stream) - len(decoder.unconsumed_tail)
        stream = decoder.unconsumed_tail
    assert decoder.eof and sum(x[1] for x in counts.values()) == info.compress_size
    for name, sizes in sorted(counts.items()):
        print(name, *sizes)
    print('EXE', len(binary), info.compress_size)
    print('licenses and ZIP records', len(raw) - info.compress_size)
    print('ZIP', len(raw))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path)
    parser.add_argument('executable', type=Path)
    args = parser.parse_args()
    audit(args.archive, args.executable)

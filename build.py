"""Local Roslyn + .NET 8.0 builder for CalamityGuildAI (no .NET SDK required)."""
import os, glob, subprocess, struct, zlib, hashlib, io
from PIL import Image, ImageDraw

# Adjust if your Steam tModLoader path differs
TML_DIR = os.environ.get('TML_DIR', r'C:\Program Files (x86)\Steam\steamapps\common\tModLoader')
CSC_EXE = os.environ.get('CSC_EXE', r'C:\Program Files (x86)\Microsoft Visual Studio\2019\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe')
SRC_DIR = os.path.dirname(os.path.abspath(__file__))
MODS_DIR = os.path.abspath(os.path.join(SRC_DIR, '..', '..', 'Mods'))

MOD_NAME = 'CalamityGuildAI19'
MOD_VERSION = '5.1.0'
DISPLAY_NAME = 'Calamity Guild AI v5.1.0 (Imperial Castle, Roman Colosseum & Megabuilds)'
TML_VERSION = '2026.10.3.1'

out_dll = os.path.join(SRC_DIR, f'{MOD_NAME}.dll')
out_tmod = os.path.join(MODS_DIR, f'{MOD_NAME}.tmod')
os.makedirs(MODS_DIR, exist_ok=True)

def build():
    net8 = os.path.join(TML_DIR, r'dotnet\shared\Microsoft.NETCore.App\8.0.0')
    cs_files = sorted(glob.glob(os.path.join(SRC_DIR, '*.cs')))
    print('Compiling CS files:', [os.path.basename(x) for x in cs_files])

    refs = [
        d for d in glob.glob(net8 + r'\*.dll')
        if os.path.basename(d).startswith(('System.', 'Microsoft.', 'netstandard', 'mscorlib'))
        and 'Native' not in os.path.basename(d)
    ] + [
        os.path.join(TML_DIR, 'tModLoader.dll'),
        os.path.join(TML_DIR, r'Libraries\FNA\1.0.0\FNA.dll'),
        os.path.join(TML_DIR, r'Libraries\ReLogic\1.0.0\ReLogic.dll'),
        os.path.join(TML_DIR, r'Libraries\monomod.utils\25.0.10\lib\net8.0\MonoMod.Utils.dll'),
        os.path.join(TML_DIR, r'Libraries\mono.cecil\0.11.6\lib\netstandard2.0\Mono.Cecil.dll'),
        os.path.join(TML_DIR, r'Libraries\log4net\2.0.8.0\log4net.dll'),
    ]

    rsp = os.path.join(SRC_DIR, 'build.rsp')
    with open(rsp, 'w', encoding='utf-8') as f:
        f.write('/target:library\n/nostdlib+\n/optimize+\n/langversion:8.0\n')
        f.write(f'/out:"{out_dll}"\n')
        for r in refs:
            f.write(f'/reference:"{r}"\n')
        for cs in cs_files:
            f.write(f'"{cs}"\n')

    res = subprocess.run([CSC_EXE, '/noconfig', f'@{rsp}'], capture_output=True, text=True)
    if res.stdout: print(res.stdout)
    if res.stderr: print(res.stderr)
    os.remove(rsp)
    if res.returncode != 0:
        raise SystemExit(res.returncode)

    img = Image.new('RGBA', (12, 12), (0, 0, 0, 0))
    px = img.load()
    for y in range(12):
        for x in range(12):
            dist = abs(x - 5.5) + abs(y - 5.5)
            if dist <= 3.5: px[x, y] = (255, 255, 255, 255)
            elif dist <= 5.0: px[x, y] = (25, 10, 10, 255)
    rawimg_bytes = struct.pack('<iii', 1, 12, 12) + img.tobytes()

    custom_icon_path = os.path.join(SRC_DIR, 'icon.png')
    if os.path.exists(custom_icon_path):
        icon = Image.open(custom_icon_path).convert('RGBA').resize((80, 80), Image.LANCZOS)
    else:
        icon = Image.new('RGBA', (80, 80), (18, 16, 30, 255))
        dr = ImageDraw.Draw(icon)
        dr.rounded_rectangle([(6, 6), (74, 74)], radius=14, outline=(255, 88, 88, 255), width=4)
        dr.polygon([(40, 14), (62, 40), (40, 66), (18, 40)], fill=(235, 70, 80, 255), outline=(255, 230, 200, 255))
        dr.polygon([(40, 25), (52, 40), (40, 55), (28, 40)], fill=(130, 225, 255, 255))
    ibuf = io.BytesIO(); icon.save(ibuf, format='PNG'); icon_png = ibuf.getvalue()
    sbuf = io.BytesIO(); icon.resize((30, 30), Image.LANCZOS).save(sbuf, format='PNG'); icon_small_png = sbuf.getvalue()

    desc = open(os.path.join(SRC_DIR, 'description.txt'), encoding='utf-8').read().strip()
    hjson_path = os.path.join(SRC_DIR, 'Localization', f'en-US_Mods.{MOD_NAME}.hjson')
    en_hjson = open(hjson_path, 'rb').read()

    def wstr(s):
        b = s.encode('utf-8'); n = len(b); out = bytearray()
        while True:
            byte = n & 0x7f; n >>= 7
            out.append(byte | 0x80 if n else byte)
            if not n: break
        return bytes(out) + b

    info_bytes = (
        wstr('sortAfter') + wstr('CalamityMod') + wstr('CalamitySimpleWhipAddon') + wstr('Clamity') + wstr('CalamityHunt') + wstr('AlchemistNPCLite') + wstr('Fargowiltas') + wstr('ImproveGame') + wstr('MagicStorage') + wstr('MoreAIPlayer') + wstr('AICompanion') + wstr('AnimeOverhaul') + wstr('ArmorReforge') + b'\x00' +
        wstr('author') + wstr('Kirito') +
        wstr('version') + wstr(MOD_VERSION) +
        wstr('displayName') + wstr(DISPLAY_NAME) +
        wstr('description') + wstr(desc) +
        wstr('!hideCode') + wstr('!hideResources') +
        wstr('buildVersion') + wstr(TML_VERSION) +
        b'\x00'
    )

    dll_bytes = open(out_dll, 'rb').read()
    files = [
        (f'{MOD_NAME}.dll', dll_bytes),
        ('Info', info_bytes),
        ('description.txt', desc.encode('utf-8')),
        ('icon.png', icon_png),
        ('icon_small.png', icon_small_png),
        ('RedTeamIcon.rawimg', rawimg_bytes),
        (f'Localization/en-US_Mods.{MOD_NAME}.hjson', en_hjson),
    ]

    entries_meta, entries_data = bytearray(), bytearray()
    for name, raw in files:
        comp = (zlib.compressobj(6, zlib.DEFLATED, -15).compress(raw) + zlib.compressobj(6, zlib.DEFLATED, -15).flush()) if False else raw
        if len(raw) > 1024:
            c = zlib.compressobj(6, zlib.DEFLATED, -15)
            comp = c.compress(raw) + c.flush()
            if len(comp) >= len(raw): comp = raw
        entries_meta += wstr(name) + struct.pack('<ii', len(raw), len(comp))
        entries_data += comp

    body = wstr(MOD_NAME) + wstr(MOD_VERSION) + struct.pack('<i', len(files)) + bytes(entries_meta) + bytes(entries_data)
    sha1 = hashlib.sha1(body).digest()
    tmod_bytes = b'TMOD' + wstr(TML_VERSION) + sha1 + (b'\x00' * 256) + struct.pack('<i', len(body)) + body
    open(out_tmod, 'wb').write(tmod_bytes)
    os.remove(out_dll)
    print(f'WROTE {out_tmod} ({len(tmod_bytes)} bytes)')

if __name__ == '__main__':
    build()

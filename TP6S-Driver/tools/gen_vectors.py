"""Generate golden vectors: <name>.gray (u16 w, u16 h, w*h gray bytes) + <name>.expected (native output)."""
import sys, os, random, struct
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emu import Emu
so, outdir = sys.argv[1], sys.argv[2]
os.makedirs(outdir, exist_ok=True)
random.seed(42)
cases = {
    'black8': (576, 8, lambda x, y: 0),
    'white5': (576, 5, lambda x, y: 255),
    'random37': (576, 37, lambda x, y: random.randrange(256)),
    'ramp1': (576, 1, lambda x, y: (x * 256) // 576),
    'stripes2000': (576, 2000, lambda x, y: 0 if (x // 3 + y // 5) % 2 else 255),   # >256 frames: seq wrap
    'narrow300': (300, 9, lambda x, y: 0 if (x + y) % 7 == 0 else 255),
    'edge127_129': (576, 4, lambda x, y: [127, 128, 129, 130][y]),
}
for density in (7, 12, 15):
    cases['dens%d' % density] = (576, 3, lambda x, y: 0 if x % 2 else 255)
for name, (w, h, fn) in cases.items():
    e = Emu(so)  # fresh instance: sequence counter starts at 1, like a fresh connection
    e.jcall('Java_com_yk_common_YkDataPacket_init', [0])
    gray = bytes(fn(x, y) for y in range(h) for x in range(w))
    rgba = b''.join(bytes([g, g, g, 255]) for g in gray)
    d = int(name[4:]) if name.startswith('dens') else 12
    out = e.call_sep_img('EM_300DPI_2INCH', w, h, rgba, 85, d, True, True, False, 0, 0)
    open(os.path.join(outdir, name + '.gray'), 'wb').write(struct.pack('<HHB', w, h, d) + gray)
    open(os.path.join(outdir, name + '.expected'), 'wb').write(out)
    print(name, w, h, d, len(out))

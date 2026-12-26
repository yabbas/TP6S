"""Decompile classes matching a prefix from the dex files into an output dir."""
import sys, os
from loguru import logger
logger.remove()
from androguard.core.dex import DEX
from androguard.core.analysis.analysis import Analysis
from androguard.decompiler.decompiler import DecompilerDAD

apkdir, outdir = sys.argv[1], sys.argv[2]
prefixes = sys.argv[3:]
dx = Analysis()
dexes = []
for f in ('classes.dex', 'classes2.dex', 'classes3.dex'):
    d = DEX(open(os.path.join(apkdir, f), 'rb').read())
    dexes.append(d)
    dx.add(d)
dx.create_xref()
for d in dexes:
    d.set_decompiler(DecompilerDAD(d, dx))
    for c in d.get_classes():
        n = c.get_name()
        if any(n.startswith(p) for p in prefixes):
            path = os.path.join(outdir, n[1:-1].replace('/', os.sep).replace('$', '_') + '.java')
            os.makedirs(os.path.dirname(path), exist_ok=True)
            try:
                src = c.get_source()
            except Exception as e:
                src = '// decompile failed: %r\n' % e
            with open(path, 'a', encoding='utf-8') as fh:
                fh.write(src)
print('done')

"""Disassemble a function in an arm64 .so by symbol name (exact or substring), annotating bl targets."""
import sys
from elftools.elf.elffile import ELFFile
from elftools.elf.relocation import RelocationSection
import capstone

so, name = sys.argv[1], sys.argv[2]
f = ELFFile(open(so, 'rb'))
syms = {}
byaddr = {}
for s in f.get_section_by_name('.dynsym').iter_symbols():
    if s['st_value']:
        syms[s.name] = (s['st_value'], s['st_size'])
        byaddr.setdefault(s['st_value'], s.name)
# PLT: map plt stubs to import names via .rela.plt order
plt = f.get_section_by_name('.plt')
relplt = f.get_section_by_name('.rela.plt')
dynsym = f.get_section_by_name('.dynsym')
if plt and relplt:
    base = plt['sh_addr'] + 32
    for i, r in enumerate(relplt.iter_relocations()):
        byaddr[base + 16 * i] = 'PLT:' + dynsym.get_symbol(r['r_info_sym']).name
cands = [k for k in syms if k == name] or [k for k in syms if name in k]
data = open(so, 'rb').read()
md = capstone.Cs(capstone.CS_ARCH_ARM64, capstone.CS_MODE_ARM)
for k in cands[:3]:
    addr, size = syms[k]
    # file offset == vaddr for first PT_LOAD typically; compute properly
    for seg in f.iter_segments():
        if seg['p_type'] == 'PT_LOAD' and seg['p_vaddr'] <= addr < seg['p_vaddr'] + seg['p_memsz']:
            off = addr - seg['p_vaddr'] + seg['p_offset']
    print('=====', k, hex(addr), size)
    for ins in md.disasm(data[off:off + size], addr):
        extra = ''
        if ins.mnemonic in ('bl', 'b', 'adrp', 'adr') or ins.mnemonic.startswith('b.'):
            try:
                t = int(ins.op_str.split('#')[-1], 16)
                if t in byaddr: extra = '  ; ' + byaddr[t]
            except ValueError:
                pass
        print('%x: %-8s %s%s' % (ins.address, ins.mnemonic, ins.op_str, extra))

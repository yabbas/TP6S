"""Emulate libykDataPacket.so (arm64) in Unicorn to capture exact printer command bytes.

Usage as module:
    e = Emu(path_to_so)
    out = e.call_sep_img("EM_300DPI_2INCH", width, height, rgba_bytes, 85, 12, True, True, False, 0.0, 0.0)
"""
import struct, sys
from elftools.elf.elffile import ELFFile
from unicorn import Uc, UC_ARCH_ARM64, UC_MODE_ARM, UC_HOOK_CODE, UC_HOOK_MEM_UNMAPPED, UcError
from unicorn.arm64_const import *

BASE = 0x10000000
STUB = 0x30000000      # import stubs (one 'ret' per import)
JNI = 0x31000000       # JNIEnv function table + stubs
HEAP = 0x40000000
HEAP_SIZE = 0x10000000
STACK = 0x70000000
STACK_SIZE = 0x200000
TLS = 0x72000000
MISC = 0x73000000      # data imports (__sF etc), objects
END = 0x7f000000       # return address sentinel
RET = 0xd65f03c0       # 'ret'

class Emu:
    def __init__(self, path, verbose=False):
        self.verbose = verbose
        self.f = ELFFile(open(path, 'rb'))
        data = open(path, 'rb').read()
        uc = self.uc = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
        # enable FP/SIMD (CPACR_EL1.FPEN)
        uc.reg_write(UC_ARM64_REG_CPACR_EL1, 0x300000)
        top = 0
        for seg in self.f.iter_segments():
            if seg['p_type'] == 'PT_LOAD':
                top = max(top, seg['p_vaddr'] + seg['p_memsz'])
        size = (top + 0xffff) & ~0xffff
        uc.mem_map(BASE, size)
        for seg in self.f.iter_segments():
            if seg['p_type'] == 'PT_LOAD':
                uc.mem_write(BASE + seg['p_vaddr'], data[seg['p_offset']:seg['p_offset'] + seg['p_filesz']])
        for a, sz in ((STUB, 0x10000), (JNI, 0x10000), (HEAP, HEAP_SIZE), (STACK, STACK_SIZE), (TLS, 0x1000), (MISC, 0x100000), (END, 0x1000)):
            uc.mem_map(a, sz)
        uc.reg_write(UC_ARM64_REG_TPIDR_EL0, TLS)
        uc.mem_write(TLS + 0x28, struct.pack('<Q', 0x1122334455667788))  # stack guard slot
        self.heap = HEAP
        self.misc = MISC + 0x10000
        self.syms = {}
        dynsym = self.f.get_section_by_name('.dynsym')
        for s in dynsym.iter_symbols():
            if s['st_value'] and s['st_shndx'] != 'SHN_UNDEF':
                self.syms[s.name] = BASE + s['st_value']
        self.imports = {}       # stub addr -> name
        self.import_addr = {}   # name -> stub addr
        self._apply_relocs(dynsym)
        uc.mem_write(END, struct.pack('<I', RET))
        uc.hook_add(UC_HOOK_CODE, self._hook_stub, begin=STUB, end=STUB + 0x10000)
        uc.hook_add(UC_HOOK_CODE, self._hook_jni, begin=JNI + 0x2000, end=JNI + 0x10000)
        uc.hook_add(UC_HOOK_MEM_UNMAPPED, self._hook_bad)
        self._setup_jni()
        self.bitmap = None
        self.fake_time = 1765900000   # 2025-12-16 15:46:40 UTC
        self._run_init_array()

    # ---------------- loader ----------------
    def _stub_for(self, name):
        if name in self.import_addr:
            return self.import_addr[name]
        if name == '__sF':
            a = self.alloc_misc(0x400)
            self.import_addr[name] = a
            return a
        a = STUB + 4 * len(self.imports)
        self.uc.mem_write(a, struct.pack('<I', RET))
        self.imports[a] = name
        self.import_addr[name] = a
        return a

    def _apply_relocs(self, dynsym):
        uc = self.uc
        unknown = set()
        for secname in ('.rela.dyn', '.rela.plt'):
            sec = self.f.get_section_by_name(secname)
            if not sec:
                continue
            for r in sec.iter_relocations():
                t = r['r_info_type']; off = BASE + r['r_offset']; add = r['r_addend']
                if t == 1027:  # RELATIVE
                    uc.mem_write(off, struct.pack('<Q', BASE + add))
                elif t in (1025, 1026, 257):  # GLOB_DAT, JUMP_SLOT, ABS64
                    sym = dynsym.get_symbol(r['r_info_sym'])
                    if sym['st_shndx'] != 'SHN_UNDEF' and sym['st_value']:
                        v = BASE + sym['st_value']
                    else:
                        v = self._stub_for(sym.name)
                    uc.mem_write(off, struct.pack('<Q', (v + add) & 0xffffffffffffffff))
                else:
                    unknown.add(t)
        if unknown:
            print('WARN unknown reloc types', unknown, file=sys.stderr)

    def _run_init_array(self):
        for tag in self.f.get_section_by_name('.dynamic').iter_tags():
            if tag.entry.d_tag == 'DT_INIT_ARRAY':
                arr = tag.entry.d_val
            if tag.entry.d_tag == 'DT_INIT_ARRAYSZ':
                n = tag.entry.d_val // 8
        for i in range(n):
            fn = struct.unpack('<Q', self.uc.mem_read(BASE + arr + 8 * i, 8))[0]
            if fn in (0, 0xffffffffffffffff) or fn == BASE:
                continue
            try:
                self.call(fn, [])
            except Exception as ex:
                print('init_array[%d] %x failed: %s' % (i, fn - BASE, ex), file=sys.stderr)

    # ---------------- memory helpers ----------------
    def malloc(self, n):
        n = max(16, (n + 15) & ~15)
        a = self.heap
        self.heap += n + 16
        if self.heap > HEAP + HEAP_SIZE:
            raise MemoryError('emu heap exhausted')
        return a

    def alloc_misc(self, n):
        a = self.misc
        self.misc += (n + 15) & ~15
        return a

    def rd(self, a, n): return bytes(self.uc.mem_read(a, n))
    def wr(self, a, b): self.uc.mem_write(a, bytes(b))
    def r64(self, a): return struct.unpack('<Q', self.rd(a, 8))[0]
    def cstr(self, a):
        out = b''
        while True:
            c = self.rd(a, 64)
            i = c.find(b'\0')
            if i >= 0:
                return out + c[:i]
            out += c; a += 64

    def X(self, i): return self.uc.reg_read(UC_ARM64_REG_X0 + i) if i < 29 else None
    def setx0(self, v): self.uc.reg_write(UC_ARM64_REG_X0, v & 0xffffffffffffffff)

    # ---------------- import stubs ----------------
    def _hook_stub(self, uc, addr, size, ud):
        name = self.imports.get(addr)
        x = [uc.reg_read(UC_ARM64_REG_X0 + i) for i in range(8)]
        if name in ('malloc', 'posix_memalign', 'calloc', 'realloc'):
            if name == 'malloc':
                self.setx0(self.malloc(x[0]))
            elif name == 'calloc':
                n = x[0] * x[1]; a = self.malloc(n); self.wr(a, b'\0' * n); self.setx0(a)
            elif name == 'realloc':
                a = self.malloc(x[1])
                if x[0]:
                    self.wr(a, self.rd(x[0], x[1]))  # may over-read but heap is contiguous
                self.setx0(a)
            else:
                a = self.malloc(x[2] + x[1]); a = (a + x[1] - 1) & ~(x[1] - 1)
                self.wr(x[0], struct.pack('<Q', a)); self.setx0(0)
        elif name == 'free':
            pass
        elif name == 'memcpy' or name == 'memmove':
            if x[2]:
                self.wr(x[0], self.rd(x[1], x[2]))
            self.setx0(x[0])
        elif name == 'memset':
            if x[2]:
                self.wr(x[0], bytes([x[1] & 0xff]) * x[2])
            self.setx0(x[0])
        elif name == 'memcmp':
            a, b = self.rd(x[0], x[2]), self.rd(x[1], x[2])
            self.setx0(0 if a == b else (-1 if a < b else 1))
        elif name == 'memchr':
            d = self.rd(x[0], x[2]); i = d.find(bytes([x[1] & 0xff]))
            self.setx0(0 if i < 0 else x[0] + i)
        elif name == 'strlen':
            self.setx0(len(self.cstr(x[0])))
        elif name in ('strcmp', 'strncmp'):
            a, b = self.cstr(x[0]), self.cstr(x[1])
            if name == 'strncmp':
                a, b = a[:x[2]], b[:x[2]]
            self.setx0(0 if a == b else (-1 if a < b else 1))
        elif name == 'AndroidBitmap_getInfo':
            w, h = self.bitmap[0], self.bitmap[1]
            self.wr(x[2], struct.pack('<IIIiI', w, h, w * 4, 1, 0)); self.setx0(0)
        elif name == 'AndroidBitmap_lockPixels':
            self.wr(x[2], struct.pack('<Q', self.bitmap[2])); self.setx0(0)
        elif name == 'AndroidBitmap_unlockPixels':
            self.setx0(0)
        elif name in ('__stack_chk_fail', 'abort'):
            raise RuntimeError('native %s called' % name)
        elif name in ('time',):
            if x[0]:
                self.wr(x[0], struct.pack('<q', self.fake_time))
            self.setx0(self.fake_time)
        elif name in ('localtime', 'gmtime'):
            import time as _t
            t = struct.unpack('<q', self.rd(x[0], 8))[0]
            tm = _t.gmtime(t)  # deterministic: treat local time as UTC
            buf = self.alloc_misc(64)
            self.wr(buf, struct.pack('<9iqQ', tm.tm_sec, tm.tm_min, tm.tm_hour, tm.tm_mday, tm.tm_mon - 1,
                                     tm.tm_year - 1900, (tm.tm_wday + 1) % 7, tm.tm_yday - 1, 0, 0, 0))
            self.setx0(buf)
        elif name == 'difftime':
            d = float(struct.unpack('<q', struct.pack('<Q', x[0]))[0] - struct.unpack('<q', struct.pack('<Q', x[1]))[0])
            uc.reg_write(UC_ARM64_REG_Q0, struct.unpack('<Q', struct.pack('<d', d))[0])
        elif name in ('mktime', 'timegm'):
            import calendar
            f = struct.unpack('<9i', self.rd(x[0], 36))
            self.setx0(calendar.timegm((f[5] + 1900, f[4] + 1, f[3], f[2], f[1], f[0])))
        elif name in ('rand',):
            self.setx0(12345)
        elif name in ('getauxval', '__system_property_get', 'srand', '__cxa_atexit', '__cxa_finalize',
                      'pthread_mutex_lock', 'pthread_mutex_unlock', 'pthread_once', 'pthread_key_create',
                      'pthread_setspecific', 'pthread_cond_broadcast', 'pthread_rwlock_wrlock',
                      'pthread_rwlock_unlock', 'pthread_rwlock_rdlock', 'android_set_abort_message',
                      'openlog', 'syslog', 'closelog', 'fflush', 'fputc', 'fprintf', 'vfprintf', 'setlocale'):
            if self.verbose:
                print('stub', name, file=sys.stderr)
            self.setx0(0)
        elif name == 'pthread_getspecific':
            self.setx0(0)
        elif name == 'pthread_self':
            self.setx0(1)
        elif name in ('vsnprintf', '__vsnprintf_chk', 'snprintf', '__vsprintf_chk'):
            if x[1]:
                self.wr(x[0], b'\0')
            self.setx0(0)
        else:
            raise RuntimeError('unhandled import %s (lr=%x)' % (name, uc.reg_read(UC_ARM64_REG_LR) - BASE))

    # ---------------- fake JNIEnv ----------------
    def _setup_jni(self):
        # env -> [functable]; functable[i] -> JNI+0x2000+4*i
        self.env = JNI
        tbl = JNI + 0x100
        self.wr(self.env, struct.pack('<Q', tbl))
        for i in range(240):
            stub = JNI + 0x2000 + 4 * i
            self.wr(tbl + 8 * i, struct.pack('<Q', stub))
            self.wr(stub, struct.pack('<I', RET))
        self.objects = {}   # handle -> python object
        self.next_handle = 0x1000

    def new_handle(self, obj):
        h = self.next_handle; self.next_handle += 0x10
        self.objects[h] = obj
        return h

    def _hook_jni(self, uc, addr, size, ud):
        idx = (addr - JNI - 0x2000) // 4
        x = [uc.reg_read(UC_ARM64_REG_X0 + i) for i in range(8)]
        if idx == 169:   # GetStringUTFChars(env, jstring, isCopy)
            s = self.objects[x[1]]
            a = self.malloc(len(s) + 1); self.wr(a, s + b'\0')
            if x[2]:
                self.wr(x[2], b'\x01')
            self.setx0(a)
        elif idx == 170:  # ReleaseStringUTFChars
            self.setx0(0)
        elif idx == 168:  # GetStringUTFLength
            self.setx0(len(self.objects[x[1]]))
        elif idx == 176:  # NewByteArray(env, len)
            self.setx0(self.new_handle(bytearray(x[1])))
        elif idx == 208:  # SetByteArrayRegion(env, arr, start, len, buf)
            arr = self.objects[x[1]]
            arr[x[2]:x[2] + x[3]] = self.rd(x[4], x[3]) if x[3] else b''
            self.setx0(0)
        elif idx == 171:  # GetArrayLength
            self.setx0(len(self.objects[x[1]]))
        elif idx in (23, 21, 17, 228):  # DeleteLocalRef(23), ExceptionClear(17)/Check(228)
            self.setx0(0)
        elif idx == 6:    # FindClass(env, name)
            self.setx0(self.new_handle(('class', self.cstr(x[1]).decode())))
        elif idx == 31:   # GetObjectClass
            self.setx0(self.new_handle(('class', '?')))
        elif idx in (33, 113):  # GetMethodID / GetStaticMethodID
            self.setx0(self.new_handle(('method', self.cstr(x[2]).decode(), self.cstr(x[3]).decode())))
        elif idx == 29:   # NewObjectV(env, cls, mid, va_list*)
            sig = self.objects[x[2]][2]
            self.setx0(self.new_handle({'__args': self._va_args(sig, x[3])}))
        elif idx in (28, 30):  # NewObject / NewObjectA
            self.setx0(self.new_handle({}))
        elif idx in (94, 144):  # GetFieldID / GetStaticFieldID
            self.setx0(self.new_handle(('field', self.cstr(x[2]).decode(), self.cstr(x[3]).decode())))
        elif 104 <= idx <= 112:  # Set<Type>Field(env, obj, fid, val)
            fname = self.objects[x[2]][1]
            if idx == 111:
                val = struct.unpack('<f', struct.pack('<I', uc.reg_read(UC_ARM64_REG_Q0) & 0xffffffff))[0]
            elif idx == 112:
                val = struct.unpack('<d', struct.pack('<Q', uc.reg_read(UC_ARM64_REG_Q0) & (2**64 - 1)))[0]
            elif idx == 104:
                val = self.objects.get(x[3], x[3])
            else:
                val = x[3]
            obj = self.objects.setdefault(x[1], {})
            if isinstance(obj, dict):
                obj[fname] = val
            self.setx0(0)
        elif idx == 167:  # NewStringUTF
            self.setx0(self.new_handle(self.cstr(x[1]).decode('utf-8', 'replace')))
        elif idx == 184:  # GetByteArrayElements(env, arr, isCopy)
            arr = self.objects[x[1]]
            a = self.malloc(len(arr) + 1); self.wr(a, bytes(arr))
            self.setx0(a)
        elif idx == 192:  # ReleaseByteArrayElements
            self.setx0(0)
        elif idx == 200:  # GetByteArrayRegion(env, arr, start, len, buf)
            arr = self.objects[x[1]]; self.wr(x[4], bytes(arr[x[2]:x[2] + x[3]])); self.setx0(0)
        elif 34 <= idx <= 63:  # Call<Type>Method(env, obj, mid, ...)
            m = self.objects.get(x[2], ('method', '?'))[1]
            obj = self.objects.setdefault(x[1], {})
            if isinstance(obj, dict) and m == 'add':
                # CallBooleanMethodV: x[3] is a va_list holding one object reference
                h = self._va_args('(Ljava/lang/Object;)Z', x[3])[0] if (idx - 34) % 3 == 1 else x[3]
                obj.setdefault('__list', []).append(self.objects.get(h, h) if isinstance(h, int) else h)
            elif isinstance(obj, dict) and m.startswith('set'):
                d0 = struct.unpack('<d', struct.pack('<Q', uc.reg_read(UC_ARM64_REG_Q0) & (2**64 - 1)))[0]
                obj[m[3:]] = (x[3], round(d0, 4))
            self.setx0(0)
        else:
            raise RuntimeError('unhandled JNI fn index %d (lr=%x)' % (idx, uc.reg_read(UC_ARM64_REG_LR) - BASE))

    def _va_args(self, sig, va):
        """Decode an AArch64 va_list according to a JNI method signature."""
        stack, gr_top, vr_top = struct.unpack('<QQQ', self.rd(va, 24))
        gr_offs, vr_offs = struct.unpack('<ii', self.rd(va + 24, 8))
        params = sig[1:sig.index(')')]
        out = []; i = 0
        while i < len(params):
            c = params[i]
            if c == 'L':
                j = params.index(';', i); t = 'L'; i = j + 1
            elif c == '[':
                j = i
                while params[j] == '[': j += 1
                if params[j] == 'L': j = params.index(';', j)
                t = 'L'; i = j + 1
            else:
                t = c; i += 1
            if t in 'FD':
                if vr_offs < 0:
                    a = vr_top + vr_offs; vr_offs += 16
                else:
                    a = stack; stack += 8
                v = struct.unpack('<d', self.rd(a, 8))[0]
                out.append(round(v, 4))
            else:
                if gr_offs < 0:
                    a = gr_top + gr_offs; gr_offs += 8
                else:
                    a = stack; stack += 8
                v = struct.unpack('<q', self.rd(a, 8))[0]
                if t == 'L':
                    v = self.objects.get(v, v)
                elif t in 'ZBCSI':
                    v = struct.unpack('<i', struct.pack('<I', v & 0xffffffff))[0]
                out.append(v)
        return out

    def _hook_bad(self, uc, access, addr, size, value, ud):
        pc = uc.reg_read(UC_ARM64_REG_PC)
        print('BAD MEM access=%d addr=%x pc=%x (lib+%x) lr=%x' % (access, addr, pc, pc - BASE,
              uc.reg_read(UC_ARM64_REG_LR) - BASE), file=sys.stderr)
        return False

    # ---------------- calling ----------------
    def call(self, fn, args, fargs=(), stack_args=()):
        uc = self.uc
        sp = STACK + STACK_SIZE - 0x1000
        if stack_args:
            sp -= 0x100
            for i, v in enumerate(stack_args):
                uc.mem_write(sp + 8 * i, struct.pack('<Q', v & 0xffffffffffffffff))
        uc.reg_write(UC_ARM64_REG_SP, sp)
        for i, v in enumerate(args):
            uc.reg_write(UC_ARM64_REG_X0 + i, v & 0xffffffffffffffff)
        for i, v in enumerate(fargs):
            bits = struct.unpack('<I', struct.pack('<f', v))[0]
            uc.reg_write(UC_ARM64_REG_Q0 + i, bits)
        uc.reg_write(UC_ARM64_REG_LR, END)
        uc.emu_start(fn, END, timeout=0, count=0)
        return uc.reg_read(UC_ARM64_REG_X0)

    def set_bitmap(self, w, h, rgba):
        a = self.malloc(len(rgba)); self.wr(a, rgba)
        self.bitmap = (w, h, a)
        return self.new_handle(('bitmap', w, h))

    def jcall(self, name, ints=(), floats=(), stack=()):
        fn = self.syms[name]
        r = self.call(fn, [self.env, 0] + list(ints), floats, stack)
        return r

    def bytes_result(self, h):
        return bytes(self.objects[h]) if h else None

    def call_sep_img(self, ptype, w, h, rgba, i1, i2, first, last, b3, f1, f2):
        js = self.new_handle(ptype.encode())
        bm = self.set_bitmap(w, h, rgba)
        r = self.jcall('Java_com_yk_common_YkDataPacket_getPrintSepImgWithTypeCommand',
                       [js, bm, i1, i2, int(first), int(last)], [f1, f2], [int(b3)])
        return self.bytes_result(r)

    def simple(self, name, ints=()):
        return self.bytes_result(self.jcall('Java_com_yk_common_YkDataPacket_' + name, ints))

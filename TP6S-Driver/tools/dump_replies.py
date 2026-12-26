"""Map printer->host reply command bytes to the library's message types and decoded fields."""
import sys, os, struct
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emu import Emu, BASE

so = sys.argv[1]
data = open(so, 'rb').read()
TABLE, DISPATCH = 0x685c7, 0xee508
# handler address -> (type, length rule) read from cusUnpkgReceivedMsgDataType
RULES = {
    0xee508: (12, '==14'), 0xee544: (14, '>10'), 0xee554: (2, '==12 or >14'), 0xee56c: (6, '==10'),
    0xee580: (17, '>10'), 0xee590: (3, '==18'), 0xee5a4: (7, '==10'), 0xee5b8: (13, '>10'),
    0xee5c8: (5, '==10'), 0xee5dc: (4, '==18'), 0xee5f0: (8, '==10'), 0xee604: (9, '==10'),
    0xee618: (15, '>10'), 0xee62c: (11, '==11'), 0xee640: (16, '>10'), 0xee654: (10, '==10'),
    0xee668: (1, 'any'), 0xee520: (0, '-'),
}
NAMES = ('firmwareVersion voltage isTurnOn isCutterReady isBtConnected isCharging isPrinting isSuspent isUsbBusy '
         'isBtBusy isMotorOutSync isUncap isLowBattery isOverHeating isPaperOut isAllowPrint isValidPaper isUpgrading '
         'isUsbConnected isPaperLoaded density autoOffTime speed batteryPercentage updateStatus updatePkgCount deviceID '
         'deviceMac deviceBLEName hardwareVersion maxTransUnit maxUnitCount temper devicePaperType motorSyncLines '
         'isNewTaskAllowed isFullSize isUsbTaskRunning isUartTaskRunning isBtTaskRunning printTaskEvent bleTokenBytes '
         'serverSnCode').split()

def frame(cmd, payload, seq=5):
    head = bytes([0x64, cmd, seq, len(payload) & 0xff, len(payload) >> 8]) + payload
    ck = (0x12345678 + sum(head) + 0x9b) & 0xffffffff
    return head + struct.pack('<I', ck) + b'\x9b'

types = {}
for cmd in range(0x73, 0x100):
    target = DISPATCH + data[TABLE + cmd - 0x73] * 4
    t, rule = RULES.get(target, ('?', hex(target)))
    if t:
        types[cmd] = (t, rule)

def payload_len(rule):
    if rule.startswith('=='): return int(rule[2:].split()[0]) - 10
    if rule.startswith('>'): return 8
    return 4

def run(cmd, pl):
    e = Emu(so)
    e.jcall('Java_com_yk_common_YkDataPacket_init', [0])
    base = dict(zip(NAMES, e.objects[e.jcall('Java_com_yk_common_YkDataPacket_getPrinterInfo')]['__args']))
    fr = frame(cmd, pl)
    arr = e.new_handle(bytearray(fr)); mt = e.new_handle({})
    e.jcall('Java_com_yk_common_YkDataPacket_unPkgMsg2', [arr, len(fr), mt])
    info = dict(zip(NAMES, e.objects[e.jcall('Java_com_yk_common_YkDataPacket_getPrinterInfo')]['__args']))
    flags = sorted(k for k, v in e.objects[mt].items() if v and k != '__args')
    diff = {k: v for k, v in info.items() if base.get(k) != v}
    paper = None
    try:
        p = e.objects[e.jcall('Java_com_yk_common_YkDataPacket_getPaperType')]
        paper = p.get('__args')
    except Exception:
        pass
    return flags, diff, paper

def main():
    print('cmd -> (internal type, frame length rule)')
    for c, v in types.items():
        print('  0x%02X -> type %s, length %s' % (c, v[0], v[1]))
    print()
    for cmd, (t, rule) in types.items():
        n = payload_len(rule)
        pl = bytes((0x31 + i) for i in range(n))     # '1','2','3',... recognisable
        if cmd == 0xFF: pl = bytes.fromhex('a70c0b100c03552f')
        try:
            flags, diff, paper = run(cmd, pl)
            print('0x%02X len %d payload %s\n    flags %s\n    fields %s\n    paper %s' % (cmd, n, pl.hex(' '), flags, diff, paper))
        except Exception as ex:
            print('0x%02X ERR %s' % (cmd, ex))

if __name__ == '__main__':
    main()

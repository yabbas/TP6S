import sys, os, struct
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emu import Emu
NAMES='firmwareVersion voltage isTurnOn isCutterReady isBtConnected isCharging isPrinting isSuspent isUsbBusy isBtBusy isMotorOutSync isUncap isLowBattery isOverHeating isPaperOut isAllowPrint isValidPaper isUpgrading isUsbConnected isPaperLoaded density autoOffTime speed batteryPercentage updateStatus updatePkgCount deviceID deviceMac deviceBLEName hardwareVersion maxTransUnit maxUnitCount temper devicePaperType motorSyncLines isNewTaskAllowed isFullSize isUsbTaskRunning isUartTaskRunning isBtTaskRunning printTaskEvent bleTokenBytes serverSnCode'.split()
e = Emu(sys.argv[1])
e.jcall('Java_com_yk_common_YkDataPacket_init', [0])

def parse(frame):
    arr = e.new_handle(bytearray(frame))
    mt = e.new_handle({})
    e.jcall('Java_com_yk_common_YkDataPacket_unPkgMsg2', [arr, len(frame), mt])
    args = e.objects[e.jcall('Java_com_yk_common_YkDataPacket_getPrinterInfo')]['__args']; info = dict(zip(NAMES, args))
    return {k: v for k, v in e.objects[mt].items() if v}, info

def frame(volt, flags, b9, b10, b11):
    pl = struct.pack('<hH', volt, flags) + bytes([b9, b10, b11, 0x2f])
    head = bytes([0x64, 0xff, 0x0a, 8, 0]) + pl
    ck = (0x12345678 + sum(head) + 0x9b) & 0xffffffff
    return head + struct.pack('<I', ck) + b'\x9b'

for fr in ('64ff0a0800a70c0b100c03552fe95934129b', '64ff130800820c0b100c03552fcd5934129b', '64ff150800980c03100c03552fdd5934129b'):
    b = bytes.fromhex(fr)
    assert struct.unpack('<I', b[-5:-1])[0] == (0x12345678 + sum(b[:-5]) + 0x9b) & 0xffffffff, fr
print('checksum formula verified on 3 real frames')

real = bytes.fromhex('64ff0a0800a70c0b100c03552fe95934129b')
mt, base = parse(real)
print('msgtype', mt)
print('real   ', {k: v for k, v in base.items()})
_, zero = parse(frame(0xca7, 0, 0x0c, 3, 0x55))
for bit in range(16):
    _, info = parse(frame(0xca7, 1 << bit, 0x0c, 3, 0x55))
    diff = {k: v for k, v in info.items() if zero.get(k) != v}
    print('bit %2d' % bit, diff)
for v in (0xb00, 0xc00, 0xca7, 0xd80):
    _, info = parse(frame(v, 0, 0x0c, 3, 0x55))
    print('volt raw %d ->' % v, info.get('voltage'), info.get('batteryPercentage'))


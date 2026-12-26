"""Call every simple command builder in libykDataPacket.so (after init(0), the TP6-S family) and print the frames."""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emu import Emu

so = sys.argv[1]
S = lambda e, s: e.new_handle(s.encode())

calls = [
    ('getPrinterStatusCommand', []), ('getFirmwareVersionCommand', []), ('getSnCommand', []),
    ('getPaperTypeCommand', []), ('getGetAutoOffTimeCommand', []), ('getSetAutoOffTimeCommand', [0]),
    ('getSetAutoOffTimeCommand', [30]), ('getAutoSyncTimeCommand', []), ('getSyncTimeCommand', [1765900000000]),
    ('getGetRtcTimeCommand', []), ('getCutCommand', []), ('getPrintBlankLineCommand', 'f10'),
    ('getCalibSwitchCommand', []), ('getSetCalibSwitchCommand', [1]), ('getSetCalibSwitchCommand', [0]),
    ('getLanguageTypeCommand', []), ('getSetLanguageTypeCommand', [1]), ('getLcdSleepTimeCommand', []),
    ('getSetLcdSleepTimeCommand', [5]), ('getSetPaperSizeCommand', [1]), ('getSetDensityCommand', [12]),
    ('getSetPrintSpeedCommand', [85]), ('getResetCommand', []), ('getStartUpgradeFirmwareCommand', []),
    ('getVerifyAndUpgradeCommand', []), ('getBleTokenBytesCommand', []), ('getPrintCancelA01Command', []),
    ('getPrintRequestA01Command', []), ('getPrintRequestEndCommand', []),
    ('getSetBltNameCommand', ['sTP6-X']), ('setSerialNumberCommand', ['sABC123']),
    ('getAlignAfterCancelCommand', ['sEM_300DPI_2INCH']),
]
for name, args in calls:
    e = Emu(so)
    e.jcall('Java_com_yk_common_YkDataPacket_init', [0])
    try:
        if args == 'f10':
            r = e.jcall('Java_com_yk_common_YkDataPacket_' + name, [], [10.0])
            label = name + '(10.0)'
        else:
            a = [S(e, x[1:]) if isinstance(x, str) else x for x in args]
            r = e.jcall('Java_com_yk_common_YkDataPacket_' + name, a)
            label = '%s(%s)' % (name, ','.join(str(x) for x in args))
        out = e.bytes_result(r)
        print(label, '=>', out.hex(' ') if out else out)
    except Exception as ex:
        print(name, 'ERR', str(ex)[:120])

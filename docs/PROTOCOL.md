# TP6-S thermal printer protocol

## Overview

The TP6-S is a 2-inch, 300 dpi Bluetooth thermal printer. It speaks a small framed binary protocol over Bluetooth Classic SPP: every message is 0x64 … 0x9B with a command byte, a 6-bit sequence number, a length and a checksum. Printing is a stream of uncompressed 576-dot raster rows, with no handshake.

This specification was derived from three sources:

- **XLife Pro 3.19.1 (Android APK).** The Java code shows which printer profile, transport and parameters the app uses for the TP6-S. The model name TP6-S maps to the TP6 family and the PrinterTwoInch class, profile EM_300DPI_2INCH.
- **libykDataPacket.so (arm64).** This native library builds every command and parses every reply. Its functions were run in a Unicorn emulator with a fake JNI environment, so the byte streams below are the library’s real output, not a reading of disassembly.
- **A live TP6-S**. Print jobs, status queries and printer replies were exchanged with it on 2026-12-16.

Each fact carries a confidence level:

| Level | Meaning |
|---|---|
| **Verified** | Confirmed on the real printer, or byte-identical to the native library across test vectors |
| **Library** | Produced by the native library in emulation, not yet sent to a printer |
| **Inferred** | Read from code or naming; not exercised |

## Transport

The TP6-S uses Bluetooth Classic Serial Port Profile (RFCOMM), not Bluetooth Low Energy. The link is a plain bidirectional byte stream (**Verified**).

| Property | Value |
|---|---|
| Profile | SPP over RFCOMM |
| Service UUID | 00001101-0000-1000-8000-00805F9B34FB |
| Channel | Resolved through SDP from the UUID (the app never hard-codes one) |
| Pairing | Standard pairing; the app opens an insecure RFCOMM socket (createInsecureRfcommSocketToServiceRecord) |
| Advertised name | TP6-S |
| Baud rate, parity | Not applicable (virtual serial link) |
| Flow control | RFCOMM credit flow control only; no protocol-level acknowledgements |

In the app’s printer table the TP6-S has connection type 0 (Bluetooth SPP). Some other models in the same app use BLE GATT (services 0xFF00 and 0xFFF0) or TCP. Those paths are not used for this model.

**Connection lifecycle (Verified).** The host connects, then may write at any time. The printer sends status reports on its own while printing, and in reply to a status query. A host should keep a reader running for the whole connection. The app holds one connection open while the printer is selected, with a thread blocked on read().

**On Windows (Verified).** Pairing creates a “Standard Serial over Bluetooth link” COM port, which works as-is. A Winsock AF_BTH/BTHPROTO_RFCOMM socket addressed to the MAC address and the SPP UUID also works. It must use the synchronous connect(), because the ConnectEx path fails with WSAEINVAL on Bluetooth sockets.

## Frame format

Every message in both directions is one frame: a 5-byte header, the payload, a 4-byte checksum and an end marker. The overhead is 10 bytes (**Verified**).

| Offset | Size | Field | Value |
|---|---|---|---|
| 0 | 1 | Start marker | 0x64 |
| 1 | 1 | Command / message type | See the command reference |
| 2 | 1 | Sequence number | 6-bit counter (below) |
| 3 | 2 | Payload length N | Unsigned, little-endian |
| 5 | N | Payload | Command-specific |
| 5+N | 4 | Checksum | Unsigned 32-bit, little-endian (below) |
| 9+N | 1 | End marker | 0x9B |

All multi-byte integers are little-endian.

### Sequence number

The host numbers its frames from 1, adding 1 per frame and wrapping from 63 to 0. Only the low 6 bits are used. The counter starts again at 1 when the library is initialised, which the app does on every connection (**Verified**: a 2,000-row job runs … 62, 63, 0, 1 …). The printer keeps its own counter for its frames (seen: 0x0A, 0x13, 0x15). Nothing indicates that either side checks the other’s numbers.

### Checksum

The two directions differ (**Verified**):

- **Host to printer:** always 00 00 00 00. The official library never computes one, and the printer accepts the zero field.
- **Printer to host:** 0x12345678 plus the sum of every other byte of the frame, the start and end markers included, modulo 2^32. The library discards printer frames whose checksum does not match.

```
checksum = (0x12345678 + sum(b[0] .. b[4+N]) + 0x9B) mod 2^32
```

The formula matches all three frames captured from the printer, for example 64 FF 0A 08 00 A7 0C 0B 10 0C 03 55 2F + E9 59 34 12 + 9B.

### Parsing a stream

Frames arrive back to back and may be split across reads. A robust reader works like this:

1. Discard bytes up to the next 0x64.
2. Wait until 10 bytes are buffered, then read the length N.
3. Wait for 10 + N bytes. If the last byte is not 0x9B, drop the first byte and resync from step 1.
4. Optionally verify the checksum, then hand over the command byte and payload.

No frame seen in either direction carries more than 288 payload bytes. A length above a few kilobytes is a sign to resync.

## Host-to-printer command reference

Printing needs only four commands: 0x0A speed, 0x09 density, 0x00 raster and 0x02 feed, plus 0x10 for status. The table lists every command the native library builds when initialised for the TP6-S family (init(0)). Payload integers are little-endian.

| Cmd | Name | Payload | Example frame (seq 1) | Confidence |
|---|---|---|---|---|
| 0x00 | Print raster rows | 1 to 4 rows of 72 bytes (see Printing) | 64 00 01 20 01 + 288 bytes + 00 00 00 00 9B | Verified |
| 0x02 | Feed paper | u16 dots to advance | 64 02 01 02 00 AC 00 00 00 00 00 9B (172 dots) | Verified |
| 0x08 | Set auto power-off | u8 value; unit not confirmed (the status report reads 3 by default) | 64 08 01 01 00 1E 00 00 00 00 9B (30) | Library |
| 0x09 | Set print density | u8: 7 light, 12 normal, 15 dark | 64 09 01 01 00 0C 00 00 00 00 9B | Verified |
| 0x0A | Set print speed | u8; the app always sends 85 | 64 0A 01 01 00 55 00 00 00 00 9B | Verified |
| 0x0B | Firmware data packet | 512 bytes of the firmware image | 64 0B 01 00 02 + 512 bytes + 00 00 00 00 9B | Library |
| 0x0C | Firmware upgrade control | u8: 00 start, FF verify and apply | 64 0C 01 01 00 00 00 00 00 00 9B | Library |
| 0x0D | Write serial number | ASCII serial, no terminator | 64 0D 01 06 00 41 42 43 31 32 33 … (“ABC123”) | Library |
| 0x0F | Set paper size | u16 paper-size code | 64 0F 01 02 00 01 00 00 00 00 00 9B (1) | Library |
| 0x10 | Get status | none | 64 10 01 00 00 00 00 00 00 9B | Verified |
| 0x11 | Get firmware version | none | 64 11 01 00 00 00 00 00 00 9B | Library |
| 0x12, 0x17 | Get serial number | three frames: 0x12 empty, then 0x17 [10], then 0x17 [01] | 64 12 01 00 00 … 9B 64 17 02 01 00 10 … 9B 64 17 03 01 00 01 … 9B | Library |
| 0x22 | Set Bluetooth name | ASCII `AT+NAME=<name>\r\n` | 64 22 01 0F 00 41 54 2B 4E 41 4D 45 3D … 0D 0A … | Library |
| 0x29 | Set clock | Two frames: 01 + u32 seconds since 2020-01-01 00:00, then 02 + u32 Unix seconds | 64 29 01 05 00 01 E0 9D 35 0B … 64 29 02 05 00 02 E0 7E 41 69 … | Library |
| 0x72 | Get paper type | u8 01 | 64 72 01 01 00 01 00 00 00 00 9B | Library |

The XLife app sends only some of these to a TP6-S:

- **Every print:** 0x0A, 0x09, 0x00 and 0x02.
- **Status, info and settings (from the app’s `PrinterCus` class and settings screen; Inferred):** 0x10, 0x11, 0x12/0x17, 0x08 and 0x29.
- **Firmware update:** 0x0C and 0x0B.

No TP6-S code path sends 0x0D, 0x0F or 0x22; they look like factory or other-model commands.

The library also builds 0x50 (print request), 0x52 (cancel) and 0x80 (BLE token). These belong to other models (the A01 and BLE printers) and are not used for the TP6-S.

In the TP6-S profile the following builders return nothing, so the printer has no such command: read auto-off time, read clock, cut, calibration switch, language, LCD sleep, reset, end of print request.

## Printing

A print job is a flat stream of frames: speed, density, the image as raster frames of up to 4 rows each, then a paper feed. There is no job header, no page count and no end-of-job command (**Verified**: byte-identical to the library across 10 test images, and printed on the device).

1. 0x0A set speed, payload [85].
2. 0x09 set density, payload [7 | 12 | 15].
3. 0x00 raster frames, top to bottom, each carrying up to 4 rows. A job of R rows takes ceil(R / 4) frames; only the last may be shorter.
4. 0x02 feed, payload u16 172 (AC 00), which moves the last printed line past the tear bar.

All frames of one job are numbered consecutively. The app concatenates the whole job and hands it to the socket in a single write(), and the printer buffers and paces it. For a multi-page document, the Windows driver repeats steps 1 to 4 per page.

### Raster rows

| Property | Value |
|---|---|
| Head width | 576 dots = 48 mm at 300 dpi (on 57 mm paper) |
| Row length | 72 bytes, always the full width |
| Bit order | Most significant bit = leftmost dot; byte 0 = left edge |
| Bit meaning | 1 = burn (black), 0 = white |
| Compression | None |
| Rows per frame | 1 to 4 (payload 72 to 288 bytes) |
| Resolution | 300 × 300 dpi; one row = 1 dot (≈0.085 mm) of paper travel |

The library prepares images as follows (**Verified**):

- **Threshold:** a grey value ≤ 128 prints black. The app dithers photos before this step.
- **Width:** an image narrower than 576 dots is placed against the **right** edge of the row, and the left side stays white. A host that wants centred output pads the image itself.
- **Wider images:** the app scales them to 576 dots before encoding.
- **Blank rows:** they are sent as 72 zero bytes; nothing is skipped or compressed.

### Density and speed

Density sets the heat per dot. The app offers three levels for this model: light 7, normal 12, dark 15. The status report echoes the active density (12 after a normal job). Values other than these three, and speeds other than 85, are untested.

### Flow control and errors

The host never waits for an acknowledgement between frames. Pacing comes from RFCOMM flow control: when the printer’s buffer is full, writes block. While it prints, the printer sends unsolicited status frames with the printing bit set. A status frame with printing clear means the job is finished, and the app uses exactly that as its completion signal.

If paper runs out or the cover opens mid-job, the status flags say so. The library has no resume or cancel command for this model. The remaining data is lost when the host stops sending (**Inferred**; not tested on the device).

## Printer-to-host messages

The TP6-S answers with message types numbered from 0x73 up. The one that matters is 0xFF, the 8-byte status report. It arrives in reply to 0x10 and unprompted while printing. The library accepts a message only if its checksum is valid and its total length matches the type.

| Type | Meaning | Payload | Confidence |
|---|---|---|---|
| 0xFF | Status report | 8 bytes (below) | Verified |
| 0x80, 0x81 | Status report, alternative codes | Same 8-byte layout as 0xFF | Library |
| 0xF1 | Firmware version | 2 bytes, or 5 or more (below) | Library |
| 0xF2 | Serial number | ASCII text, any length | Library |
| 0x73 | Paper type | 4 bytes: type, width, length, colour (u8 each) | Library |
| 0xFE | Firmware upgrade state | 1 byte (see Session behaviour) | Library |

### Status report (0xFF)

| Offset | Size | Field | Notes |
|---|---|---|---|
| 0 | 2 | Battery voltage, raw | Signed 16-bit. Millivolts = raw × 3340 × 280 / 409600 |
| 2 | 2 | Flags | u16 bit field (next table) |
| 4 | 1 | Density | The active density (7, 12 or 15) |
| 5 | 1 | Auto power-off setting | Reads 3 by default |
| 6 | 1 | Speed | Reads 85 |
| 7 | 1 | Battery | Percent, 0 to 100 |

| Bit | Mask | Flag | Seen on the TP6-S |
|---|---|---|---|
| 0 | 0x0001 | Powered on | Always set |
| 1 | 0x0002 | Bluetooth connected | Always set |
| 2 | 0x0004 | Charging | Set on USB power |
| 3 | 0x0008 | Printing | Set during a job |
| 4 | 0x0010 | Suspended |  |
| 5 | 0x0020 | USB busy |  |
| 6 | 0x0040 | Bluetooth busy |  |
| 7 | 0x0080 | Motor out of sync |  |
| 8 | 0x0100 | Cover open |  |
| 9 | 0x0200 | Low battery |  |
| 10 | 0x0400 | Overheating |  |
| 11 | 0x0800 | Paper out |  |
| 12 | 0x1000 | Ready to print | Always set when idle or printing |
| 13 | 0x2000 | Valid paper |  |
| 14 | 0x4000 | Firmware upgrading |  |
| 15 | 0x8000 | USB connected / paper loaded |  |

Flag names are the app’s own (isTurnOn, isUncap, isAllowPrint and so on). Bits 4 to 11 and 13 to 15 were decoded from the library but not provoked on the device. Bit 0 is also reported to the app as cutter ready; the TP6-S has no cutter.

Three reports captured from the printer, with flags and voltage decoded:

| Frame | Flags | State | Voltage | Battery |
|---|---|---|---|---|
| 64 FF 0A 08 00 A7 0C 0B 10 0C 03 55 2F E9 59 34 12 9B | 0x100B | Printing | 7.40 V | 47 % |
| 64 FF 13 08 00 82 0C 0B 10 0C 03 55 2F CD 59 34 12 9B | 0x100B | Printing | 7.31 V | 47 % |
| 64 FF 15 08 00 98 0C 03 10 0C 03 55 2F DD 59 34 12 9B | 0x1003 | Idle | 7.36 V | 47 % |

**Battery voltage.** The scaling factor (3340 × 280 / 409600 ≈ 2.283 mV per count) matches a 2-cell pack reading 7.3 to 7.9 V. The app shows the Battery byte, not the voltage.

**Other lengths.** The library also parses a 12-byte form with extra task flags (new task allowed, full size, Bluetooth task running). It assigns those flags by a different rule that was not mapped. The TP6-S sends only the 8-byte form.

### Firmware version (0xF1)

The library formats the version from the payload bytes p0, p1 and so on (**Library**, from the disassembly):

- **2-byte payload:** "%02d.%02d" of p0, p1, for example 01 05 gives 01.05.
- **5 bytes or more:** "%02X%02X.%02X%02X.%02X" of p4, p3, p2, p1, p0, for example 05 04 03 02 01 gives 0102.0304.05.

## Session behaviour

A session needs no login, handshake or wake-up: the printer accepts commands as soon as the RFCOMM channel opens. Everything else is ordering and waiting on status reports.

### Printing a job

The Windows driver’s sequence, which the device accepted every time (**Verified**):

1. Open RFCOMM. A connect attempt fails if the printer is off or connected to another host, so the driver retries.
2. Send 0x10 and wait for a 0xFF report. The driver allows a few seconds before giving up.
3. Check the flags. Cover open (bit 8) or paper out (bit 11) means “do not print”; the driver waits and polls again.
4. Send the whole job (Printing section) as one stream.
5. Keep reading. The printer reports with printing set while it works, then once with it clear.
6. When printing clears, the job is done. Close the channel, or keep it open for the next job.

The official app works the same way. It tracks completion by setting a “print started” flag when it sends a job and clearing it on the first 0xFF/0x81 report whose printing bit is clear. The XLife app holds the connection open while the printer is selected.

**Timing.** Print speed, status-report intervals and idle timeouts were not measured. The printer turns itself off after its auto power-off period, which drops the connection.

### Settings

Settings commands (0x08 auto power-off, 0x29 clock) have no reply of their own. The next status report shows the new auto-off value. The firmware version (0x11) and serial number (0x12/0x17) are answered by 0xF1 and 0xF2 (**Library**).

### Firmware update

The app drives the update entirely from 0xFE replies (**Library**, from the app’s CusHelper class; not run on the device):

1. The host sends 0x0C [00] (start upgrade).
2. The printer replies 0xFE [00]. The host splits the firmware file into 512-byte pieces and sends piece 0 as a 0x0B frame.
3. After each piece the printer replies 0xFE [01] with a packet count n. The host then sends piece n.
4. When n reaches the number of pieces, the host sends 0x0C [FF] (verify and apply).
5. The printer replies 0xFE [02] on success or 0xFE [FF] on failure.

Where the packet count sits in the 0xFE reply was not mapped. The library accepts 0xFE only as a 1-byte payload.

## Worked examples

### A complete two-row print job

This job prints a 2-row image at normal density: an 8-dot black bar at the left of row 0 and a single dot at the right edge of row 1. It is 188 bytes in four frames.

```
64 0A 01 0100 55 00000000 9B        speed 85                (seq 1)
64 09 02 0100 0C 00000000 9B        density 12 (normal)     (seq 2)
64 00 03 9000                       raster, 144 bytes = 2 rows (seq 3)
   FF 00 00 … 00                    row 0: byte 0 = FF -> dots 0-7 black, 71 bytes 00
   00 00 … 00 01                    row 1: 71 bytes 00, byte 71 = 01 -> dot 575 black
   00000000 9B                      checksum (zero), end
64 02 04 0200 AC00 00000000 9B      feed 172 dots           (seq 4)
```

A taller image continues with raster frames of 4 rows (20 01 = 288-byte payload), seq 3, 4, 5 and so on, wrapping after 63 to 0.

### Status query and reply

```
host    -> 64 10 01 0000 00000000 9B                  get status
printer <- 64 FF 15 0800 980C 0310 0C 03 55 2F DD593412 9B
```

| Bytes | Field | Value |
|---|---|---|
| 64 | Start |  |
| FF | Type | Status report |
| 15 | Sequence | 21 (the printer’s own counter) |
| 08 00 | Length | 8 |
| 98 0C | Voltage, raw | 3224 → 3224 × 3340 × 280 / 409600 = 7361 mV |
| 03 10 | Flags | 0x1003: powered on, Bluetooth connected, ready; not printing |
| 0C | Density | 12 |
| 03 | Auto power-off | 3 |
| 55 | Speed | 85 |
| 2F | Battery | 47 % |
| DD 59 34 12 | Checksum | 0x123459DD |
| 9B | End |  |

### Checking the checksum

The sum of all bytes except the checksum field is 64 + FF + 15 + 08 + 00 + 98 + 0C + 03 + 10 + 0C + 03 + 55 + 2F + 9B = 0x365. Adding 0x12345678 gives 0x123459DD, sent little-endian as DD 59 34 12.

## Open questions

The printing path is fully known. These points were not settled:

- **Paper-out and cover-open mid-job.** Does the printer drop the rest of the job, pause, or resume after paper is loaded? This needs a test on the device.
- **Speed values.** What do speeds other than 85 do, and what range is valid?
- **Density range.** Are values outside 7 to 15 clamped, rejected or honoured?
- **Auto power-off unit.** The default reads 3; it may be minutes or an index into a list.
- **Firmware packet count.** Where does it sit in the 0xFE reply? How is the last piece padded when the image is not a multiple of 512 bytes?
- **Unparsed message types.** The library recognises 0x82, 0x83, 0x88 to 0x8B, 0x8F, 0xF7, 0xF8 and 0xF9 but surfaces nothing from them for this model. The app’s names suggest maximum transfer unit, motor sync lines and BLE flow control. The TP6-S was not seen to send any of them.
- **12-byte status form.** How are its extra task flags laid out?
- **Paper type codes.** What do the 0x72 request and its 0x73 reply return on a TP6-S, given that it has one paper size?
- **Raster frame size.** Does the printer accept more than 4 rows per 0x00 frame? The app never sends more.

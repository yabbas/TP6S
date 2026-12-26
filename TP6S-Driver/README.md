# TP6-S printer for Windows

Print from any Windows app (Word, browsers, Photos, PDF readers, Notepad…) to the **TP6-S** Bluetooth
thermal printer.

## How it works

```
Any app ──► Windows print spooler ──► Microsoft IPP Class Driver (built into Windows)
        ──► tp6s.exe service on 127.0.0.1:8631 (PWG raster, 300 dpi)
        ──► dithering + TP6-S protocol ──► Bluetooth SPP (RFCOMM) ──► printer
```

* **No unsigned driver.** Windows 10/11 needs signed driver packages, so this project doesn't install
  driver files. A small background service acts as a local "driverless" (IPP Everywhere) printer.
  Windows then uses its built-in class driver, so the printer works like any other, with print
  preview, paper sizes and quality settings.
* **The protocol is the official app's.** It was taken from the XLife Pro 3.19.1 APK
  (`libykDataPacket.so`, profile `EM_300DPI_2INCH`). The ARM64 native code was run in an emulator to
  capture reference output, and `tp6s selftest` checks that this encoder's output is byte-identical
  to it.

## Install

1. Pair the TP6-S in **Settings → Bluetooth & devices** (it shows up as `TP6-S`).
2. Run `dist\TP6S-Printer-Setup-<version>.exe` and accept the admin prompt. Nothing else is needed:
   the .NET runtime is bundled.

Setup does three things:

- Installs `tp6s.exe` to `C:\Program Files\TP6S`.
- Registers a hidden sign-in task, *TP6-S printer service*, for all users, and starts the service.
- Adds a printer named **TP6-S**.

It also adds a Start-menu shortcut to the status page. On the last page you can print a test page.

To uninstall, use **Settings → Apps → Installed apps → TP6-S Printer**. This removes the printer, the
task and the program. Your per-user settings in `%LOCALAPPDATA%\TP6S` are kept.

Silent install and uninstall: `TP6S-Printer-Setup-<version>.exe /VERYSILENT`, then
`"C:\Program Files\TP6S\unins000.exe" /VERYSILENT`. Setup writes a log of its steps to
`%TEMP%\tp6s-setup.log`.

### Building the installer

Building needs the .NET 8+ SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php). Run:

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\build.ps1
```

The script publishes a self-contained, compressed single-file `tp6s.exe` into `installer\payload`. It
then runs the self-test and compiles `installer\TP6S.iss` into `dist\`. The version comes from
`<Version>` in `src\TP6S.csproj`.

### Without the installer

`install.ps1` and `uninstall.ps1` still work as a per-user alternative that uses the framework-dependent
build in `bin\` (this needs the .NET Desktop Runtime 8+). Don't mix the two methods; Setup removes a
script install that it finds.

## Printing

| Windows setting | Effect |
|---|---|
| **Paper size** `57x40mm` … `57x500mm` | Real 57 mm roll; 48 mm (576 dots) printable, 4.1 mm side margins. Default 57×100 mm. |
| **Paper size** A4 / Letter / 4×6 | The page is scaled down to the 48 mm width (handy for documents and photos). |
| **Quality** Draft / Normal / High | Print density light (7) / your default / dark (15). |
| **Copies** | Repeated by the service. |

Blank paper at the end of each page is trimmed automatically, so a long page size suits receipts
and notes of any length. Each page ends with about 15 mm of paper feed so it clears the tear bar,
the same as the official app.

If the printer is off, out of paper or has its cover open, the job waits (up to 10 minutes) and the
Windows queue shows the reason. It prints once the problem is fixed.

## Settings: `%LOCALAPPDATA%\TP6S\config.json`

Restart the service after a change: sign out and back in, or run
`Stop-ScheduledTask "TP6-S printer service"; Start-ScheduledTask "TP6-S printer service"`.

| Key | Default | Meaning |
|---|---|---|
| `DeviceName` | `TP6-S` | Paired Bluetooth name to look for |
| `BluetoothAddress` | – | Fixed address, e.g. `00:11:22:33:44:55` (overrides `DeviceName`) |
| `ComPort` | – | Use a Bluetooth COM port (e.g. `COM7`) instead of a direct socket |
| `Density` | `normal` | `light`, `normal`, `dark`, or a number 1–30 |
| `Dithering` | `auto` | `auto` (crisp text, halftoned photos), `threshold`, `dither` |
| `TrimTrailingBlank` / `TrimLeadingBlank` | `true` / `false` | Remove blank paper |
| `TrimKeepMm` | `2` | Margin kept when trimming |
| `FeedDots` | `172` | Feed after each page (300 dots = 25.4 mm) |
| `WaitForPrinterMinutes` | `10` | How long a job waits for the printer to be ready |
| `SavePreviews` | `false` | Save each printed page as a PNG in `%LOCALAPPDATA%\TP6S\previews` |
| `IppPort` | `8631` | Local service port (Setup always adds the printer on 8631; if you change this, re-add the printer at `http://127.0.0.1:N/ipp/print`) |

## Command line

```
tp6s status                     battery, paper and cover state
tp6s test-page                  print a test page directly
tp6s print photo.jpg            print an image directly  [--density dark] [--dither dither]
tp6s print x.png --preview p.png    show what would print, without printing
tp6s devices                    list paired Bluetooth devices
tp6s selftest tests\vectors     verify the encoder against the official app's output
```

Status page with recent jobs: <http://127.0.0.1:8631/>. Log: `%LOCALAPPDATA%\TP6S\tp6s.log`.

## TP6-S protocol notes

Every frame: `64 | cmd | seq | len (u16 LE) | payload | checksum (u32 LE) | 9B`

* `seq`: per-connection 6-bit counter that starts at 1 and wraps 63 → 0.
* Checksum: host → printer is always `0`. Printer → host is `0x12345678 + sum(every other byte)`.
* A page is `0A [85]` (speed), then `09 [density]`, then `00 [≤4 rows × 72 bytes]` raster packets
  (MSB = leftmost dot, 1 = black), then `02 [172, 0]` (feed).
* Status (`FF`, 8 bytes): `i16 voltage raw` (× 3340 × 280 / 409600 mV), `u16 flags`, density,
  auto-off, speed, battery %. Flag bits: 0 on, 1 BT connected, 2 charging, 3 printing, 4 suspended,
  7 motor out of sync, 8 cover open, 9 low battery, 10 overheating, 11 paper out, 12 ready to print,
  14 upgrading. Query with command `10` (no payload).
* Transport: Bluetooth Classic SPP, UUID `00001101-0000-1000-8000-00805F9B34FB`. The app sends each
  job in a single write, with no acknowledgement protocol.

`tools/` contains the scripts used to get this from the APK. They need Python with `androguard`,
`unicorn`, `capstone` and `pyelftools`. `emu.py` loads the arm64 `libykDataPacket.so` in Unicorn with a
fake JNI environment and calls the real print functions.

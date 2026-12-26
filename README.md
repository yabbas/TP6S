# TP6-S printer drivers

Unofficial drivers for the **TP6-S**, a 2-inch, 300 dpi Bluetooth thermal printer. They let you print from any
app through the normal print dialog, without the vendor's app.

| | What it is | Install |
|---|---|---|
| [Android](TP6S-Android/) | A print service for Android 8.0 and later | `TP6S-Printer-<version>.apk` from [Releases](../../releases) |
| [Windows](TP6S-Driver/) | A local IPP printer for Windows 10 and 11 | `TP6S-Printer-Setup-<version>.exe` from [Releases](../../releases) |
| [Protocol](docs/PROTOCOL.md) | The printer's Bluetooth protocol, documented | |

Both drivers use the same encoder design, and both are tested against the same reference output in
`TP6S-Driver/tests/vectors`, which was captured from the official app's encoder.

This project is not affiliated with or endorsed by the printer's manufacturer.

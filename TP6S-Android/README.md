# TP6-S printer for Android

Print from any Android app that has a Print option (Chrome, Photos, Docs, PDF viewers…) to the **TP6-S** Bluetooth
thermal printer. Needs Android 8.0 or later.

```
Any app ──► Android print dialog ──► this print service (PDF, rendered at 300 dpi)
        ──► dithering + TP6-S protocol ──► Bluetooth SPP (RFCOMM) ──► printer
```

## Install

1. Install `TP6S-Printer-<version>.apk` from [Releases](../../../releases). Android asks you to allow installs from
   your browser or file manager.
2. Switch the printer on, open **TP6-S Printer** and tap **Find printer**. Allow Bluetooth access when asked.
3. Tap **Print test page**.

Don't pair the printer in Android's Bluetooth settings: it isn't needed, and pairing can stall. If a half-finished
entry for it is there, choose *Forget*.

Then choose **Print** in any app and pick **TP6-S**. If it isn't listed, tap **Print service settings** in the app and
check that *TP6-S Printer* is on.

The printer accepts one connection at a time. If it can't be reached, close the vendor's app and disconnect other
phones and PCs.

## Printing

| Setting | Effect |
|---|---|
| Paper size 57 × 60 … 57 × 500 mm | Real 57 mm roll, printed at true size. Default 57 × 100 mm. |
| Paper size A4, A6, Letter, 4 × 6 | The page is scaled down to the width of the print head. |
| Orientation: landscape | The page is turned so that its long edge runs along the roll. |

If the printer is off, out of paper or has its cover open, the job waits for up to 10 minutes and the print
notification shows the reason.

The app's settings are print density, image handling (crisp text or halftoned photos) and trimming of blank paper at
the end of each page. The app has no internet permission.

## Status

Tested on the Android 15 emulator against a simulated printer, and against the official app's encoder output. Not yet
tested with a real TP6-S over Bluetooth from a phone.

## Build

Needs JDK 17 or later and the Android SDK (`ANDROID_HOME`). Run from this folder:

```
./gradlew testDebugUnitTest lintDebug assembleDebug
```

Release builds are signed with the key described in `~/.android/tp6s-signing.properties` (`storeFile`,
`storePassword`, `keyAlias`), or with the debug key if that file doesn't exist.

## Code

| Package | Contents |
|---|---|
| `protocol` | Frame encoder and status parser ([protocol notes](../docs/PROTOCOL.md)) |
| `imaging` | Page layout, trimming, dithering |
| `print` | Print service, printer discovery, Bluetooth connection |

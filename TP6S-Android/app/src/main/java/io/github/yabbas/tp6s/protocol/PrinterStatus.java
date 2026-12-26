package io.github.yabbas.tp6s.protocol;

import java.util.ArrayList;
import java.util.List;

/** Decoded 0xFF status report. */
public final class PrinterStatus {
    public final int flags;
    public final int density;
    public final int batteryPercent;

    PrinterStatus(byte[] p) {
        flags = (p[2] & 0xFF) | (p[3] & 0xFF) << 8;
        density = p[4] & 0xFF;
        batteryPercent = p[7] & 0xFF;
    }

    private boolean bit(int n) { return (flags & (1 << n)) != 0; }

    public boolean charging() { return bit(2); }
    public boolean printing() { return bit(3); }
    public boolean coverOpen() { return bit(8); }
    public boolean lowBattery() { return bit(9); }
    public boolean overheating() { return bit(10); }
    public boolean paperOut() { return bit(11); }

    /** True when the printer cannot print until somebody does something about it. */
    public boolean hasError() { return coverOpen() || paperOut() || overheating(); }

    public String problems() {
        List<String> parts = new ArrayList<>();
        if (paperOut()) parts.add("paper out");
        if (coverOpen()) parts.add("cover open");
        if (overheating()) parts.add("overheating");
        return String.join(", ", parts);
    }

    public String describe() {
        List<String> parts = new ArrayList<>();
        if (hasError()) parts.add(problems());
        if (lowBattery()) parts.add("low battery");
        if (printing()) parts.add("printing");
        if (charging()) parts.add("charging");
        if (parts.isEmpty()) parts.add("ready");
        return String.join(", ", parts) + "; battery " + batteryPercent + "%";
    }
}

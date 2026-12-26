package io.github.yabbas.tp6s.protocol;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/** Incremental parser for printer-to-host frames; returns the status reports it finds. */
public final class FrameReader {
    private static final int MAX_PAYLOAD = 4096;
    private byte[] buf = new byte[0];

    public List<PrinterStatus> feed(byte[] data, int length) {
        int old = buf.length;
        buf = Arrays.copyOf(buf, old + length);
        System.arraycopy(data, 0, buf, old, length);

        List<PrinterStatus> found = new ArrayList<>();
        int pos = 0;
        while (pos < buf.length) {
            if ((buf[pos] & 0xFF) != Protocol.FRAME_START) { pos++; continue; }
            if (buf.length - pos < Protocol.FRAME_OVERHEAD) break;
            int len = (buf[pos + 3] & 0xFF) | (buf[pos + 4] & 0xFF) << 8;
            if (len > MAX_PAYLOAD) { pos++; continue; }          // implausible: resync
            int total = len + Protocol.FRAME_OVERHEAD;
            if (buf.length - pos < total) break;
            if (!valid(buf, pos, total)) { pos++; continue; }
            if ((buf[pos + 1] & 0xFF) == Protocol.MSG_STATUS && len >= 8)
                found.add(new PrinterStatus(Arrays.copyOfRange(buf, pos + 5, pos + 5 + len)));
            pos += total;
        }
        buf = Arrays.copyOfRange(buf, pos, buf.length);
        return found;
    }

    /** End marker present, and checksum = 0x12345678 + the sum of every other byte. */
    private static boolean valid(byte[] b, int start, int total) {
        int end = start + total - 1;
        if ((b[end] & 0xFF) != Protocol.FRAME_END) return false;
        int sum = 0x12345678 + Protocol.FRAME_END;
        for (int i = start; i < end - 4; i++) sum += b[i] & 0xFF;
        int got = (b[end - 4] & 0xFF) | (b[end - 3] & 0xFF) << 8 | (b[end - 2] & 0xFF) << 16 | (b[end - 1] & 0xFF) << 24;
        return got == sum;
    }
}

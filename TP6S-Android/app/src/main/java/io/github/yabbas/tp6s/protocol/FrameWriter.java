package io.github.yabbas.tp6s.protocol;

import java.io.ByteArrayOutputStream;

/** Builds host-to-printer frames. Use one instance per connection: it holds the sequence counter. */
public final class FrameWriter {
    private int seq = 1;

    public void write(ByteArrayOutputStream out, int cmd, byte[] payload, int offset, int length) {
        out.write(Protocol.FRAME_START);
        out.write(cmd);
        out.write(seq);
        seq = (seq + 1) & 0x3F;                 // 6-bit counter: ..., 62, 63, 0, 1, ...
        out.write(length);
        out.write(length >> 8);
        out.write(payload, offset, length);
        for (int i = 0; i < 4; i++) out.write(0);   // host frames carry a zero checksum
        out.write(Protocol.FRAME_END);
    }

    public byte[] statusQuery() {
        ByteArrayOutputStream out = new ByteArrayOutputStream(Protocol.FRAME_OVERHEAD);
        write(out, Protocol.CMD_GET_STATUS, new byte[0], 0, 0);
        return out.toByteArray();
    }

    /** One page: speed, density, raster packets of up to 4 rows, then a paper feed. */
    public byte[] page(MonoBitmap page, int density) {
        int bpl = Protocol.BYTES_PER_LINE;
        ByteArrayOutputStream out = new ByteArrayOutputStream(page.data.length + page.height * 3 + 64);
        write(out, Protocol.CMD_SET_SPEED, new byte[] {(byte) Protocol.DEFAULT_SPEED}, 0, 1);
        write(out, Protocol.CMD_SET_DENSITY, new byte[] {(byte) density}, 0, 1);
        for (int y = 0; y < page.height; y += Protocol.MAX_ROWS_PER_PACKET) {
            int rows = Math.min(Protocol.MAX_ROWS_PER_PACKET, page.height - y);
            write(out, Protocol.CMD_RASTER, page.data, y * bpl, rows * bpl);
        }
        int feed = Protocol.DEFAULT_FEED_DOTS;
        write(out, Protocol.CMD_FEED, new byte[] {(byte) feed, (byte) (feed >> 8)}, 0, 2);
        return out.toByteArray();
    }

    /**
     * End of the last whole frame that fits in [start, start + max), so that stopping between slices never
     * leaves the printer waiting for the rest of a frame. Always advances by at least one frame.
     */
    public static int sliceEnd(byte[] frames, int start, int max) {
        int end = start;
        while (end < frames.length) {
            int len = (frames[end + 3] & 0xFF) | (frames[end + 4] & 0xFF) << 8;
            int next = end + len + Protocol.FRAME_OVERHEAD;
            if (end > start && next - start > max) break;
            end = next;
        }
        return end;
    }
}

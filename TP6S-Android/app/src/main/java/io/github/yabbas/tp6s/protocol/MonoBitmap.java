package io.github.yabbas.tp6s.protocol;

/** 1-bit image, 576 dots wide. Bit set = black; the most significant bit is the leftmost dot. */
public final class MonoBitmap {
    public final int height;
    public final byte[] data;

    public MonoBitmap(int height) {
        this.height = height;
        this.data = new byte[height * Protocol.BYTES_PER_LINE];
    }

    public void setBlack(int x, int y) {
        data[y * Protocol.BYTES_PER_LINE + (x >> 3)] |= (byte) (0x80 >> (x & 7));
    }

    public boolean isBlack(int x, int y) {
        return (data[y * Protocol.BYTES_PER_LINE + (x >> 3)] & (0x80 >> (x & 7))) != 0;
    }
}

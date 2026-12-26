package io.github.yabbas.tp6s.imaging;

import io.github.yabbas.tp6s.protocol.MonoBitmap;
import io.github.yabbas.tp6s.protocol.Protocol;

import java.util.Arrays;

/** 8-bit greyscale image, 0 = black, 255 = white. Same processing as the Windows driver. */
public final class GrayImage {
    public enum Dither { AUTO, THRESHOLD, DITHER }

    public final int width, height;
    public final byte[] pixels;

    public GrayImage(int width, int height, byte[] pixels) {
        if (pixels.length != width * height) throw new IllegalArgumentException("pixel buffer size mismatch");
        this.width = width;
        this.height = height;
        this.pixels = pixels;
    }

    private int at(int x, int y) { return pixels[y * width + x] & 0xFF; }

    /** Average each 2x2 block (used to turn a double-size render into a clean downscale). */
    public GrayImage halve() {
        int w = width / 2, h = height / 2;
        byte[] out = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                out[y * w + x] = (byte) ((at(2 * x, 2 * y) + at(2 * x + 1, 2 * y)
                        + at(2 * x, 2 * y + 1) + at(2 * x + 1, 2 * y + 1) + 2) / 4);
        return new GrayImage(w, h, out);
    }

    /** Remove blank rows at the bottom, keeping a small margin. */
    public GrayImage trimBottom(int keepRows) {
        int bottom = height;
        while (bottom > 0 && rowIsWhite(bottom - 1)) bottom--;
        bottom = Math.max(1, Math.min(height, bottom + keepRows));
        return bottom == height ? this : new GrayImage(width, bottom, Arrays.copyOf(pixels, bottom * width));
    }

    private boolean rowIsWhite(int y) {
        for (int x = 0; x < width; x++) if (at(x, y) < 250) return false;
        return true;
    }

    /**
     * AUTO: error diffusion for mid-tones only, so text stays crisp while photos are halftoned.
     * THRESHOLD: hard cut at 50 %. DITHER: error diffusion everywhere.
     */
    public MonoBitmap toMono(Dither mode) {
        if (width != Protocol.DOTS_PER_LINE) throw new IllegalStateException("image must be 576 dots wide");
        switch (mode) {
            case THRESHOLD: return threshold(127);
            case DITHER: return floydSteinberg(-1, 256);
            default: return floydSteinberg(40, 215);
        }
    }

    public MonoBitmap threshold(int limit) {
        MonoBitmap out = new MonoBitmap(height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (at(x, y) <= limit) out.setBlack(x, y);
        return out;
    }

    /** Serpentine Floyd-Steinberg. Pixels at or beyond the snap limits do not take part in the diffusion. */
    private MonoBitmap floydSteinberg(int snapLow, int snapHigh) {
        MonoBitmap mono = new MonoBitmap(height);
        float[] cur = new float[width + 2], next = new float[width + 2];
        for (int y = 0; y < height; y++) {
            Arrays.fill(next, 0);
            int d = (y & 1) == 0 ? 1 : -1;
            for (int i = 0; i < width; i++) {
                int x = d > 0 ? i : width - 1 - i;
                int orig = at(x, y);
                if (orig <= snapLow) { mono.setBlack(x, y); continue; }
                if (orig >= snapHigh) continue;
                float old = orig + cur[x + 1];
                boolean black = old < 128;
                if (black) mono.setBlack(x, y);
                float err = black ? old : old - 255;
                cur[x + 1 + d] += err * 7 / 16f;
                next[x + 1 - d] += err * 3 / 16f;
                next[x + 1] += err * 5 / 16f;
                next[x + 1 + d] += err / 16f;
            }
            float[] t = cur; cur = next; next = t;
        }
        return mono;
    }
}

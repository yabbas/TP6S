package io.github.yabbas.tp6s.imaging;

import io.github.yabbas.tp6s.protocol.Protocol;

/**
 * How a PDF page (in points) maps to the 576-dot print head.
 * Landscape pages are turned so that their long edge runs along the roll. Roll-width pages (up to about 59 mm)
 * print at true size with the unprintable side margins cut off; wider pages are scaled down to the head width.
 */
public final class PageLayout {
    private static final int MAX_TRUE_SIZE_DOTS = 700;

    public final boolean rotate;
    /** Render at twice the final size, then halve, for smoother downscaling. */
    public final boolean supersample;
    /** Points to rendered pixels. */
    public final float scale;
    /** Horizontal shift in rendered pixels. */
    public final float offsetX;
    /** Rendered size in pixels. */
    public final int width, height;

    public PageLayout(int pageWidthPt, int pageHeightPt) {
        rotate = pageWidthPt > pageHeightPt;
        int w = rotate ? pageHeightPt : pageWidthPt;
        int h = rotate ? pageWidthPt : pageHeightPt;
        float trueScale = Protocol.DPI / 72f;
        supersample = w * trueScale > MAX_TRUE_SIZE_DOTS;
        int factor = supersample ? 2 : 1;
        width = Protocol.DOTS_PER_LINE * factor;
        scale = supersample ? (float) width / w : trueScale;
        offsetX = (width - w * scale) / 2;
        height = Math.max(1, Math.round(h * scale / factor)) * factor;
    }
}

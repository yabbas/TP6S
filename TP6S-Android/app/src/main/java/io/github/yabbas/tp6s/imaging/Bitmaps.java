package io.github.yabbas.tp6s.imaging;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.graphics.pdf.PdfRenderer;

import io.github.yabbas.tp6s.protocol.Protocol;

/** Turns Android bitmaps and PDF pages into greyscale images 576 dots wide. */
public final class Bitmaps {
    private Bitmaps() {}

    public static GrayImage renderPage(PdfRenderer.Page page) {
        PageLayout l = new PageLayout(page.getWidth(), page.getHeight());
        Bitmap bmp = Bitmap.createBitmap(l.width, l.height, Bitmap.Config.ARGB_8888);
        try {
            bmp.eraseColor(Color.WHITE);
            Matrix m = new Matrix();
            if (l.rotate) {
                m.postRotate(90);
                m.postTranslate(page.getHeight(), 0);
            }
            m.postScale(l.scale, l.scale);
            m.postTranslate(l.offsetX, 0);
            page.render(bmp, null, m, PdfRenderer.Page.RENDER_MODE_FOR_PRINT);
            GrayImage g = toGray(bmp);
            return l.supersample ? g.halve() : g;
        } finally {
            bmp.recycle();
        }
    }

    static GrayImage toGray(Bitmap bmp) {
        int w = bmp.getWidth(), h = bmp.getHeight();
        byte[] out = new byte[w * h];
        int[] row = new int[w];
        for (int y = 0; y < h; y++) {
            bmp.getPixels(row, 0, w, 0, y, w, 1);
            for (int x = 0; x < w; x++) {
                int c = row[x];
                out[y * w + x] = (byte) ((Color.red(c) * 299 + Color.green(c) * 587 + Color.blue(c) * 114 + 500) / 1000);
            }
        }
        return new GrayImage(w, h, out);
    }

    public static GrayImage testPage() {
        int w = Protocol.DOTS_PER_LINE, h = 560;
        Bitmap bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        try {
            bmp.eraseColor(Color.WHITE);
            Canvas c = new Canvas(bmp);
            Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
            p.setStyle(Paint.Style.STROKE);
            p.setStrokeWidth(4);
            c.drawRect(2, 2, w - 2, h - 2, p);           // touches both edges of the print head
            p.setStyle(Paint.Style.FILL);
            p.setTextAlign(Paint.Align.CENTER);
            p.setTypeface(Typeface.DEFAULT_BOLD);
            p.setTextSize(68);
            c.drawText("TP6-S", w / 2f, 100, p);
            p.setTypeface(Typeface.DEFAULT);
            p.setTextSize(32);
            c.drawText("Android test page", w / 2f, 155, p);
            p.setTextSize(24);
            c.drawText("300 dpi, 576 dots per line", w / 2f, 200, p);
            for (int x = 0; x < 500; x++) {              // grey ramp: checks halftoning
                int v = x * 255 / 499;
                p.setColor(Color.rgb(v, v, v));
                c.drawRect(38 + x, 240, 39 + x, 340, p);
            }
            p.setColor(Color.BLACK);
            for (int i = 0, x = 38; i < 8; i++) {        // line pairs from 1 to 8 dots
                for (int k = 0; k < 4; k++, x += 2 * (i + 1)) c.drawRect(x, 380, x + i + 1, 500, p);
                x += 24;
            }
            return toGray(bmp);
        } finally {
            bmp.recycle();
        }
    }
}

package io.github.yabbas.tp6s.print;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertTrue;

import android.content.ComponentName;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.pdf.PdfDocument;
import android.graphics.pdf.PdfRenderer;
import android.os.Parcel;
import android.os.ParcelFileDescriptor;
import android.print.PrintAttributes;
import android.print.PrinterCapabilitiesInfo;
import android.print.PrinterId;

import androidx.test.ext.junit.runners.AndroidJUnit4;
import androidx.test.platform.app.InstrumentationRegistry;

import io.github.yabbas.tp6s.imaging.Bitmaps;
import io.github.yabbas.tp6s.imaging.GrayImage;
import io.github.yabbas.tp6s.protocol.MonoBitmap;

import org.junit.Test;
import org.junit.runner.RunWith;

import java.io.File;
import java.io.FileOutputStream;

@RunWith(AndroidJUnit4.class)
public class DeviceTest {
    /** Renders a one-page PDF that has a black square of 20 pt at (x, y). */
    private static GrayImage render(int w, int h, float x, float y) throws Exception {
        File f = File.createTempFile("test", ".pdf",
                InstrumentationRegistry.getInstrumentation().getTargetContext().getCacheDir());
        try {
            PdfDocument doc = new PdfDocument();
            PdfDocument.Page p = doc.startPage(new PdfDocument.PageInfo.Builder(w, h, 1).create());
            Paint paint = new Paint();
            paint.setColor(Color.BLACK);
            p.getCanvas().drawRect(x, y, x + 20, y + 20, paint);
            doc.finishPage(p);
            try (FileOutputStream out = new FileOutputStream(f)) { doc.writeTo(out); }
            doc.close();
            try (ParcelFileDescriptor fd = ParcelFileDescriptor.open(f, ParcelFileDescriptor.MODE_READ_ONLY);
                 PdfRenderer r = new PdfRenderer(fd); PdfRenderer.Page page = r.openPage(0)) {
                return Bitmaps.renderPage(page);
            }
        } finally {
            f.delete();
        }
    }

    /** Bounds of the dark pixels: left, top, right, bottom (exclusive). */
    private static void assertInk(GrayImage g, int left, int top, int right, int bottom) {
        int l = g.width, t = g.height, r = 0, b = 0;
        for (int y = 0; y < g.height; y++)
            for (int x = 0; x < g.width; x++)
                if ((g.pixels[y * g.width + x] & 0xFF) < 128) {
                    l = Math.min(l, x); t = Math.min(t, y); r = Math.max(r, x + 1); b = Math.max(b, y + 1);
                }
        String got = l + "," + t + "," + r + "," + b;
        assertEquals("left of " + got, left, l, 2);
        assertEquals("top of " + got, top, t, 2);
        assertEquals("right of " + got, right, r, 2);
        assertEquals("bottom of " + got, bottom, b, 2);
    }

    @Test public void rollPageIsTrueSize() throws Exception {
        GrayImage g = render(162, 283, 50, 100);          // 57 x 100 mm; 300/72 dots per point, 49.5 cropped
        assertEquals(576, g.width);
        assertInk(g, 159, 417, 242, 500);
    }

    @Test public void widePageIsScaledDown() throws Exception {
        GrayImage g = render(595, 842, 100, 200);         // A4; 576/595 dots per point
        assertEquals(576, g.width);
        assertEquals(815, g.height);
        assertInk(g, 97, 194, 116, 213);
    }

    @Test public void landscapePageIsTurnedClockwise() throws Exception {
        GrayImage g = render(283, 162, 10, 30);           // top-left corner goes to the top right
        assertEquals(576, g.width);
        assertEquals(1179, g.height);
        // x = (162 - 30 - 20) * 300/72 - 49.5, y = 10 * 300/72
        assertInk(g, 417, 42, 501, 125);
    }

    @Test public void testPageReachesBothEdges() {
        MonoBitmap m = Bitmaps.testPage().toMono(GrayImage.Dither.AUTO);
        assertTrue(m.isBlack(0, 300) && m.isBlack(575, 300));
    }

    @Test public void capabilitiesAreValid() {
        Parcel parcel = Parcel.obtain();                  // PrinterId has no public constructor
        parcel.writeParcelable(new ComponentName("a", "b"), 0);
        parcel.writeString("x");
        parcel.setDataPosition(0);
        PrinterCapabilitiesInfo c = DiscoverySession.capabilities(PrinterId.CREATOR.createFromParcel(parcel));
        parcel.recycle();
        assertEquals(11, c.getMediaSizes().size());
        assertEquals("roll_57x100", c.getDefaults().getMediaSize().getId());
        assertEquals(PrintAttributes.COLOR_MODE_MONOCHROME, c.getColorModes());
    }
}

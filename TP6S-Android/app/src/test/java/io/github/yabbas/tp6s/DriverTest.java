package io.github.yabbas.tp6s;

import static org.junit.Assert.assertArrayEquals;
import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import io.github.yabbas.tp6s.imaging.GrayImage;
import io.github.yabbas.tp6s.imaging.PageLayout;
import io.github.yabbas.tp6s.protocol.FrameReader;
import io.github.yabbas.tp6s.protocol.FrameWriter;
import io.github.yabbas.tp6s.protocol.MonoBitmap;
import io.github.yabbas.tp6s.protocol.PrinterStatus;

import org.junit.Test;

import java.io.File;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

public class DriverTest {
    private static final String PRINTING = "64ff0a0800a70c0b100c03552fe95934129b";
    private static final String IDLE = "64ff150800980c03100c03552fdd5934129b";

    private static byte[] hex(String s) {
        byte[] b = new byte[s.length() / 2];
        for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(s.substring(2 * i, 2 * i + 2), 16);
        return b;
    }

    /** The encoder must be byte-identical to the official app's native library. */
    @Test public void matchesOfficialEncoder() throws Exception {
        File[] files = new File(System.getProperty("tp6s.vectors")).listFiles((d, n) -> n.endsWith(".gray"));
        assertEquals(10, files.length);
        for (File f : files) {
            byte[] raw = Files.readAllBytes(f.toPath());
            int w = (raw[0] & 0xFF) | (raw[1] & 0xFF) << 8, h = (raw[2] & 0xFF) | (raw[3] & 0xFF) << 8;
            byte[] px = new byte[576 * h];                // the library right-aligns narrow images
            Arrays.fill(px, (byte) 255);
            for (int y = 0; y < h; y++) System.arraycopy(raw, 5 + y * w, px, y * 576 + 576 - w, w);
            byte[] expected = Files.readAllBytes(new File(f.getPath().replace(".gray", ".expected")).toPath());
            byte[] actual = new FrameWriter().page(new GrayImage(576, h, px).threshold(128), raw[4]);
            assertArrayEquals(f.getName(), expected, actual);
        }
    }

    /** Real frames captured from a printer, delivered one byte at a time after line noise. */
    @Test public void parsesStatusReports() {
        FrameReader r = new FrameReader();
        List<PrinterStatus> all = new ArrayList<>();
        for (byte b : hex("0064ffffff" + PRINTING + IDLE)) all.addAll(r.feed(new byte[] {b}, 1));
        assertEquals(2, all.size());
        assertTrue(all.get(0).printing());
        assertEquals(47, all.get(0).batteryPercent);
        assertEquals(12, all.get(0).density);
        assertFalse(all.get(1).printing());
        assertFalse(all.get(1).hasError());
    }

    @Test public void rejectsBadChecksum() {
        byte[] f = hex(IDLE);
        f[7] ^= 0x08;
        assertTrue(new FrameReader().feed(f, f.length).isEmpty());
    }

    @Test public void slicesFallOnFrameBoundaries() {
        byte[] job = new FrameWriter().page(new MonoBitmap(500), 12);
        int pos = 0, slices = 0;
        while (pos < job.length) {
            int end = FrameWriter.sliceEnd(job, pos, 16384);
            assertTrue(end > pos && end - pos <= 16384);
            assertEquals((byte) 0x64, job[pos]);
            assertEquals((byte) 0x9B, job[end - 1]);
            pos = end;
            slices++;
        }
        assertEquals(job.length, pos);
        assertEquals(3, slices);
    }

    @Test public void layoutKeepsRollPagesAtTrueSize() {
        PageLayout l = new PageLayout(162, 283);          // 57 x 100 mm
        assertFalse(l.rotate);
        assertFalse(l.supersample);
        assertEquals(576, l.width);
        assertEquals(1179, l.height);
        assertEquals(-49.5f, l.offsetX, 0.01f);
    }

    @Test public void layoutScalesAndRotates() {
        PageLayout a4 = new PageLayout(595, 842);
        assertTrue(a4.supersample);
        assertEquals(1152, a4.width);
        assertEquals(1630, a4.height);
        PageLayout roll = new PageLayout(283, 162);       // landscape: runs along the roll
        assertTrue(roll.rotate);
        assertEquals(1179, roll.height);
    }

    @Test public void trimsAndDithers() {
        byte[] px = new byte[576 * 100];
        Arrays.fill(px, (byte) 255);
        Arrays.fill(px, 0, 576 * 40, (byte) 128);
        GrayImage g = new GrayImage(576, 100, px).trimBottom(24);
        assertEquals(64, g.height);
        for (GrayImage.Dither d : List.of(GrayImage.Dither.AUTO, GrayImage.Dither.DITHER)) {
            MonoBitmap m = g.toMono(d);
            int black = 0;
            for (int y = 0; y < 40; y++) for (int x = 0; x < 576; x++) if (m.isBlack(x, y)) black++;
            assertEquals("50 % grey", 0.5, black / (576.0 * 40), 0.02);
        }
    }
}

package io.github.yabbas.tp6s.protocol;

/** TP6-S wire constants. See docs/PROTOCOL.md in the repository. */
public final class Protocol {
    private Protocol() {}

    public static final int FRAME_START = 0x64;
    public static final int FRAME_END = 0x9B;
    public static final int FRAME_OVERHEAD = 10;

    public static final int DOTS_PER_LINE = 576;   // about 48.8 mm at 300 dpi
    public static final int BYTES_PER_LINE = DOTS_PER_LINE / 8;
    public static final int DPI = 300;
    public static final int MAX_ROWS_PER_PACKET = 4;

    public static final int CMD_RASTER = 0x00;
    public static final int CMD_FEED = 0x02;
    public static final int CMD_SET_DENSITY = 0x09;
    public static final int CMD_SET_SPEED = 0x0A;
    public static final int CMD_GET_STATUS = 0x10;
    public static final int MSG_STATUS = 0xFF;

    /** The official app always sends these for the TP6-S. */
    public static final int DEFAULT_SPEED = 85;
    public static final int DEFAULT_FEED_DOTS = 172;

    public static final int DENSITY_LIGHT = 7;
    public static final int DENSITY_NORMAL = 12;
    public static final int DENSITY_DARK = 15;
}

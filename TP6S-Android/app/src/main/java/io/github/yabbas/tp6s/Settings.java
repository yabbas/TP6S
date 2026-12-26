package io.github.yabbas.tp6s;

import android.content.Context;
import android.content.SharedPreferences;

import io.github.yabbas.tp6s.imaging.GrayImage;
import io.github.yabbas.tp6s.protocol.Protocol;

/** User settings, shared by the settings screen and the print service. */
public final class Settings {
    private static final int[] DENSITIES = {Protocol.DENSITY_LIGHT, Protocol.DENSITY_NORMAL, Protocol.DENSITY_DARK};
    private final SharedPreferences prefs;

    public Settings(Context context) {
        prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE);
    }

    /** Bluetooth address of the chosen printer, or null to use any paired TP6-S. */
    public String address() { return prefs.getString("address", null); }
    /** Its name when it was chosen; Android does not remember the names of unpaired devices. */
    public String name() { return prefs.getString("name", null); }
    public void setPrinter(String address, String name) {
        prefs.edit().putString("address", address).putString("name", name).apply();
    }

    public int densityIndex() { return prefs.getInt("density", 1); }
    public void setDensityIndex(int i) { prefs.edit().putInt("density", i).apply(); }
    public int density() { return DENSITIES[densityIndex()]; }

    public int ditherIndex() { return prefs.getInt("dither", 0); }
    public void setDitherIndex(int i) { prefs.edit().putInt("dither", i).apply(); }
    public GrayImage.Dither dither() { return GrayImage.Dither.values()[ditherIndex()]; }

    public boolean trim() { return prefs.getBoolean("trim", true); }
    public void setTrim(boolean on) { prefs.edit().putBoolean("trim", on).apply(); }
}

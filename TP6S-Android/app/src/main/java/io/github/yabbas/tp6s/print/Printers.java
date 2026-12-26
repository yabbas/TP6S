package io.github.yabbas.tp6s.print;

import android.Manifest;
import android.annotation.SuppressLint;
import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothDevice;
import android.bluetooth.BluetoothManager;
import android.content.Context;
import android.content.pm.PackageManager;
import android.os.Build;

import io.github.yabbas.tp6s.Settings;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Knows which printers can be used. The TP6-S needs no pairing (the official app never pairs it), so a printer
 * found by a scan is used directly by its address.
 */
@SuppressLint("MissingPermission")   // every path checks hasPermission first
public final class Printers {
    private Printers() {}

    public static boolean hasPermission(Context c) {
        return Build.VERSION.SDK_INT < Build.VERSION_CODES.S
                || c.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED;
    }

    /** Permissions needed to scan for printers and connect to them. */
    public static String[] scanPermissions() {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.S
                ? new String[] {Manifest.permission.BLUETOOTH_SCAN, Manifest.permission.BLUETOOTH_CONNECT}
                : new String[] {Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION};
    }

    public static boolean canScan(Context c) {
        return c.checkSelfPermission(scanPermissions()[0]) == PackageManager.PERMISSION_GRANTED && hasPermission(c);
    }

    public static BluetoothAdapter adapter(Context c) {
        BluetoothManager m = c.getSystemService(BluetoothManager.class);
        return m == null ? null : m.getAdapter();
    }

    /** All paired devices; empty without permission or while Bluetooth is off. */
    public static List<BluetoothDevice> paired(Context c) {
        BluetoothAdapter a = adapter(c);
        if (a == null || !hasPermission(c)) return new ArrayList<>();
        return new ArrayList<>(a.getBondedDevices());
    }

    /** The printer chosen in the settings, or else every paired TP6-S. */
    public static List<BluetoothDevice> available(Context c) {
        String chosen = new Settings(c).address();
        List<BluetoothDevice> out = new ArrayList<>();
        if (chosen == null) {
            for (BluetoothDevice d : paired(c)) if (isTp6s(d.getName())) out.add(d);
        } else if (hasPermission(c) && adapter(c) != null) {
            out.add(adapter(c).getRemoteDevice(chosen));
        }
        return out;
    }

    public static String label(Context c, BluetoothDevice d) {
        String name = d.getName();
        Settings s = new Settings(c);
        if (name == null && d.getAddress().equals(s.address())) name = s.name();
        return name == null ? d.getAddress() : name;
    }

    public static boolean isTp6s(String name) {
        return name != null && name.toUpperCase(Locale.ROOT).startsWith("TP6");
    }
}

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

/** Finds paired printers. Pairing itself is left to Android's Bluetooth settings. */
@SuppressLint("MissingPermission")   // every path checks hasPermission first
public final class Printers {
    private Printers() {}

    public static boolean hasPermission(Context c) {
        return Build.VERSION.SDK_INT < Build.VERSION_CODES.S
                || c.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED;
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
        for (BluetoothDevice d : paired(c))
            if (chosen != null ? chosen.equals(d.getAddress()) : isTp6s(d.getName())) out.add(d);
        return out;
    }

    public static String label(BluetoothDevice d) {
        String name = d.getName();
        return name == null ? d.getAddress() : name;
    }

    private static boolean isTp6s(String name) {
        return name != null && name.toUpperCase(Locale.ROOT).startsWith("TP6");
    }
}

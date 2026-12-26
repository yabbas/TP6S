package io.github.yabbas.tp6s;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothDevice;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.view.View;
import android.widget.AdapterView;
import android.widget.ArrayAdapter;
import android.widget.Spinner;
import android.widget.Switch;
import android.widget.TextView;

import io.github.yabbas.tp6s.imaging.Bitmaps;
import io.github.yabbas.tp6s.imaging.GrayImage;
import io.github.yabbas.tp6s.print.PrintTask;
import io.github.yabbas.tp6s.print.Printers;
import io.github.yabbas.tp6s.protocol.PrinterStatus;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CancellationException;
import java.util.function.IntConsumer;

/** Settings screen, also opened from Android's print service settings. */
@SuppressLint("MissingPermission")   // scans start only after canScan
public final class MainActivity extends Activity {
    private static final long WAIT_MS = 20_000;

    private Settings settings;
    private TextView status;
    private PrintTask running;
    private final Map<String, String> found = new LinkedHashMap<>();   // address -> name, from scans
    private boolean scanning;

    private final BroadcastReceiver scanResults = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            if (!scanning) return;
            if (BluetoothAdapter.ACTION_DISCOVERY_FINISHED.equals(i.getAction())) {
                stopScan();
                status.setText(R.string.not_found);
                return;
            }
            BluetoothDevice d = i.getParcelableExtra(BluetoothDevice.EXTRA_DEVICE);
            String name = i.getStringExtra(BluetoothDevice.EXTRA_NAME);
            // The printer speaks Bluetooth Classic; an LE-only entry with the same name could not be used
            if (d == null || name == null || d.getType() == BluetoothDevice.DEVICE_TYPE_LE) return;
            found.put(d.getAddress(), name);
            if (Printers.isTp6s(name)) {
                stopScan();
                settings.setPrinter(d.getAddress(), name);
                status.setText(getString(R.string.found, name));
            }
            refresh();
        }
    };

    private interface Job { String run(PrintTask task) throws Exception; }

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.main);
        settings = new Settings(this);
        status = findViewById(R.id.status);

        choose(R.id.density, settings.densityIndex(), settings::setDensityIndex);
        choose(R.id.dithering, settings.ditherIndex(), settings::setDitherIndex);
        Switch trim = findViewById(R.id.trim);
        trim.setChecked(settings.trim());
        trim.setOnCheckedChangeListener((v, on) -> settings.setTrim(on));

        click(R.id.find, this::findPrinter);
        click(R.id.pair, () -> startActivity(new Intent(android.provider.Settings.ACTION_BLUETOOTH_SETTINGS)));
        click(R.id.printSettings, () -> startActivity(new Intent(android.provider.Settings.ACTION_PRINT_SETTINGS)));
        click(R.id.cancel, () -> { if (running != null) running.cancel(); });
        click(R.id.check, () -> start(task -> {
            PrinterStatus s = task.status();
            return s == null ? getString(R.string.no_status) : s.describe();
        }));
        click(R.id.test, () -> start(task -> {
            task.print(new PrintTask.Pages() {
                @Override public int count() { return 1; }
                @Override public GrayImage render(int index) { return Bitmaps.testPage(); }
            }, 1);
            return getString(R.string.done);
        }));
    }

    @Override
    protected void onResume() {
        super.onResume();
        refresh();
    }

    @Override
    protected void onPause() {
        stopScan();
        super.onPause();
    }

    @Override
    protected void onDestroy() {
        if (running != null) running.cancel();
        super.onDestroy();
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        refresh();
        if (Printers.canScan(this)) findPrinter();
    }

    private void refresh() {
        List<String> labels = new ArrayList<>(), addresses = new ArrayList<>();
        labels.add(getString(R.string.printer_auto));
        addresses.add(null);
        String chosen = settings.address();
        Map<String, String> known = new LinkedHashMap<>();
        if (chosen != null) known.put(chosen, settings.name() == null ? chosen : settings.name());
        for (BluetoothDevice d : Printers.paired(this)) known.put(d.getAddress(), Printers.label(this, d));
        known.putAll(found);
        known.forEach((address, name) -> {
            labels.add(name + "  (" + address + ")");
            addresses.add(address);
        });
        ArrayAdapter<String> list = new ArrayAdapter<>(this, android.R.layout.simple_spinner_item, labels);
        list.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        Spinner printer = findViewById(R.id.printer);
        printer.setOnItemSelectedListener(null);
        printer.setAdapter(list);
        choose(R.id.printer, addresses.indexOf(chosen), i -> {
            String address = addresses.get(i);
            settings.setPrinter(address, known.get(address));
        });
    }

    private void findPrinter() {
        if (running != null || scanning) return;
        if (!Printers.canScan(this)) {
            askPermission();
            return;
        }
        BluetoothAdapter adapter = Printers.adapter(this);
        if (adapter == null || !adapter.isEnabled()) {
            status.setText(R.string.bluetooth_off);
            return;
        }
        IntentFilter filter = new IntentFilter(BluetoothDevice.ACTION_FOUND);
        filter.addAction(BluetoothDevice.ACTION_NAME_CHANGED);
        filter.addAction(BluetoothAdapter.ACTION_DISCOVERY_FINISHED);
        // Only the system can send these broadcasts
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) registerReceiver(scanResults, filter, RECEIVER_EXPORTED);
        else registerReceiver(scanResults, filter);
        scanning = true;
        findViewById(R.id.find).setEnabled(false);
        status.setText(R.string.scanning);
        if (!adapter.startDiscovery()) {
            stopScan();
            status.setText(R.string.scan_failed);
        }
    }

    /** Also needed before connecting: a running scan makes Bluetooth connections slow or fail. */
    private void stopScan() {
        if (!scanning) return;
        scanning = false;
        unregisterReceiver(scanResults);
        findViewById(R.id.find).setEnabled(true);
        if (Printers.canScan(this)) Printers.adapter(this).cancelDiscovery();
        if (getString(R.string.scanning).contentEquals(status.getText())) status.setText("");
    }

    private void askPermission() {
        String[] permissions = Printers.scanPermissions();
        boolean asked = getPreferences(MODE_PRIVATE).getBoolean("askedToScan", false);
        if (asked && !shouldShowRequestPermissionRationale(permissions[0])) {
            // Denied for good: Android no longer shows the prompt, so open the app's settings page
            startActivity(new Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.fromParts("package", getPackageName(), null)));
            return;
        }
        getPreferences(MODE_PRIVATE).edit().putBoolean("askedToScan", true).apply();
        requestPermissions(permissions, 1);
    }

    /** Runs a printer action in the background and shows its result. */
    private void start(Job job) {
        if (running != null) return;
        stopScan();
        if (!Printers.hasPermission(this)) {
            status.setText(R.string.need_permission);
            return;
        }
        List<BluetoothDevice> devices = Printers.available(this);
        if (devices.isEmpty()) {
            status.setText(R.string.not_paired);
            return;
        }
        PrintTask task = new PrintTask(this, devices.get(0).getAddress(), WAIT_MS, new PrintTask.Listener() {
            @Override public void onWaiting(String reason) { show(reason); }
            @Override public void onPrinting() { show(getString(R.string.working)); }
        });
        running = task;
        setBusy(true);
        status.setText(R.string.working);
        new Thread(() -> {
            String result;
            try {
                result = job.run(task);
            } catch (CancellationException e) {
                result = getString(R.string.cancelled);
            } catch (Exception e) {
                result = e.getMessage() != null ? e.getMessage() : e.toString();
            }
            String text = result;
            runOnUiThread(() -> {
                running = null;
                setBusy(false);
                status.setText(text);
            });
        }, "TP6-S task").start();
    }

    private void show(String text) { runOnUiThread(() -> status.setText(text)); }

    private void setBusy(boolean busy) {
        findViewById(R.id.find).setEnabled(!busy);
        findViewById(R.id.check).setEnabled(!busy);
        findViewById(R.id.test).setEnabled(!busy);
        findViewById(R.id.cancel).setVisibility(busy ? View.VISIBLE : View.GONE);
    }

    private void click(int id, Runnable action) { findViewById(id).setOnClickListener(v -> action.run()); }

    private void choose(int id, int selected, IntConsumer onChange) {
        Spinner s = findViewById(id);
        s.setSelection(selected, false);
        s.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> p, View v, int position, long rowId) { onChange.accept(position); }
            @Override public void onNothingSelected(AdapterView<?> p) { }
        });
    }
}

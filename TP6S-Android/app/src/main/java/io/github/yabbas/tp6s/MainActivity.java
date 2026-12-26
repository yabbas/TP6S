package io.github.yabbas.tp6s;

import android.Manifest;
import android.app.Activity;
import android.bluetooth.BluetoothDevice;
import android.content.Intent;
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
import java.util.List;
import java.util.concurrent.CancellationException;
import java.util.function.IntConsumer;

/** Settings screen, also opened from Android's print service settings. */
public final class MainActivity extends Activity {
    private static final long WAIT_MS = 20_000;

    private Settings settings;
    private TextView status;
    private PrintTask running;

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

        click(R.id.permission, this::askPermission);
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
    protected void onDestroy() {
        if (running != null) running.cancel();
        super.onDestroy();
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        refresh();
    }

    private void refresh() {
        boolean allowed = Printers.hasPermission(this);
        findViewById(R.id.permission).setVisibility(allowed ? View.GONE : View.VISIBLE);

        List<String> labels = new ArrayList<>(), addresses = new ArrayList<>();
        labels.add(getString(R.string.printer_auto));
        addresses.add(null);
        String chosen = settings.address();
        for (BluetoothDevice d : Printers.paired(this)) {
            labels.add(Printers.label(d) + "  (" + d.getAddress() + ")");
            addresses.add(d.getAddress());
        }
        if (chosen != null && !addresses.contains(chosen)) {     // Bluetooth off, or no longer paired
            labels.add(chosen);
            addresses.add(chosen);
        }
        ArrayAdapter<String> list = new ArrayAdapter<>(this, android.R.layout.simple_spinner_item, labels);
        list.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        Spinner printer = findViewById(R.id.printer);
        printer.setOnItemSelectedListener(null);
        printer.setAdapter(list);
        choose(R.id.printer, addresses.indexOf(chosen), i -> settings.setAddress(addresses.get(i)));

        if (running != null) return;
        String needed = getString(R.string.need_permission);
        if (!allowed) status.setText(needed);
        else if (needed.contentEquals(status.getText())) status.setText("");
    }

    private void askPermission() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) return;
        String p = Manifest.permission.BLUETOOTH_CONNECT;
        boolean asked = getPreferences(MODE_PRIVATE).getBoolean("asked", false);
        if (asked && !shouldShowRequestPermissionRationale(p)) {
            // Denied for good: Android no longer shows the prompt, so open the app's settings page
            startActivity(new Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.fromParts("package", getPackageName(), null)));
            return;
        }
        getPreferences(MODE_PRIVATE).edit().putBoolean("asked", true).apply();
        requestPermissions(new String[] {p}, 1);
    }

    /** Runs a printer action in the background and shows its result. */
    private void start(Job job) {
        if (running != null) return;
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

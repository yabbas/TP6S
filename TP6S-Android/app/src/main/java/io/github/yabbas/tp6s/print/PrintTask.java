package io.github.yabbas.tp6s.print;

import android.bluetooth.BluetoothAdapter;
import android.content.Context;
import android.os.SystemClock;
import android.util.Log;

import io.github.yabbas.tp6s.Settings;
import io.github.yabbas.tp6s.imaging.GrayImage;
import io.github.yabbas.tp6s.protocol.PrinterStatus;
import io.github.yabbas.tp6s.protocol.Protocol;

import java.io.IOException;
import java.util.concurrent.CancellationException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.locks.ReentrantLock;

/** Sends pages to the printer, waiting for it to be reachable and ready. Runs on a background thread. */
public final class PrintTask {
    /** Pages of a job, each 576 dots wide. */
    public interface Pages {
        int count();
        GrayImage render(int index) throws IOException;
    }

    /** Progress callbacks, called on the background thread. */
    public interface Listener {
        /** The job is waiting for the user, for example to load paper. */
        void onWaiting(String reason);
        void onPrinting();
    }

    private static final String TAG = "TP6S";
    private static final int TRIM_KEEP_ROWS = Math.round(2 / 25.4f * Protocol.DPI);   // 2 mm
    private static final long PRINT_TIMEOUT_MS = TimeUnit.MINUTES.toMillis(3);
    /** The printer accepts one connection at a time, shared by print jobs and the settings screen. */
    private static final ReentrantLock PRINTER = new ReentrantLock(true);

    private final Context context;
    private final String address;
    private final long waitMs;
    private final Listener listener;
    private volatile boolean cancelled;
    private volatile PrinterConnection connection;

    public PrintTask(Context context, String address, long waitMs, Listener listener) {
        this.context = context.getApplicationContext();
        this.address = address;
        this.waitMs = waitMs;
        this.listener = listener;
    }

    public void cancel() {
        cancelled = true;
        PrinterConnection c = connection;
        if (c != null) c.close();
    }

    public boolean isCancelled() { return cancelled; }

    /** Prints every page. Throws CancellationException after cancel(). */
    public void print(Pages pages, int copies) throws IOException, InterruptedException {
        Settings settings = new Settings(context);
        run(() -> {
            waitForReady();
            for (int copy = 0; copy < copies; copy++) {
                for (int i = 0; i < pages.count(); i++) {
                    checkCancelled();
                    GrayImage g = pages.render(i);
                    if (settings.trim()) g = g.trimBottom(TRIM_KEEP_ROWS);
                    connection.sendPage(g.toMono(settings.dither()), settings.density());
                }
            }
            connection.waitUntilIdle(PRINT_TIMEOUT_MS);
            return null;
        });
    }

    /** One status report, or null if the printer connected but did not answer. */
    public PrinterStatus status() throws IOException, InterruptedException {
        return run(() -> connection.queryStatus(3000));
    }

    private interface Action<T> { T run() throws IOException, InterruptedException; }

    private <T> T run(Action<T> action) throws IOException, InterruptedException {
        while (!PRINTER.tryLock(300, TimeUnit.MILLISECONDS)) checkCancelled();
        try {
            connect();
            return action.run();
        } catch (IOException e) {
            checkCancelled();      // closing the socket is how cancel() interrupts blocked I/O
            throw e;
        } finally {
            PrinterConnection c = connection;
            if (c != null) c.close();
            PRINTER.unlock();
        }
    }

    private void connect() throws IOException, InterruptedException {
        long deadline = SystemClock.elapsedRealtime() + waitMs;
        for (int attempt = 1; ; attempt++) {
            checkCancelled();
            if (!Printers.hasPermission(context))
                throw new IOException("Bluetooth access is not allowed. Open the TP6-S Printer app.");
            BluetoothAdapter adapter = Printers.adapter(context);
            String problem;
            if (adapter == null || !adapter.isEnabled()) {
                problem = "Bluetooth is off";
            } else {
                PrinterConnection c = null;
                try {
                    c = new PrinterConnection(adapter.getRemoteDevice(address));
                    connection = c;
                    checkCancelled();
                    c.connect();
                    listener.onPrinting();
                    return;
                } catch (IOException e) {
                    if (c != null) c.close();
                    Log.w(TAG, "Connect attempt " + attempt + " failed: " + e.getMessage());
                    problem = "Cannot reach the TP6-S. Switch it on and keep it nearby.";
                }
            }
            checkCancelled();
            if (SystemClock.elapsedRealtime() >= deadline) throw new IOException(problem);
            listener.onWaiting(problem);
            pause(attempt < 3 ? 2000 : 8000);
        }
    }

    private void waitForReady() throws IOException, InterruptedException {
        long deadline = SystemClock.elapsedRealtime() + waitMs;
        while (true) {
            checkCancelled();
            PrinterStatus s = connection.queryStatus(3000);
            if (s == null || !s.hasError()) {      // no answer: the printer may still print, so try
                listener.onPrinting();
                return;
            }
            String problem = "TP6-S: " + s.problems();
            if (SystemClock.elapsedRealtime() >= deadline) throw new IOException(problem);
            listener.onWaiting(problem);
            pause(3000);
        }
    }

    private void pause(long ms) throws InterruptedException {
        for (long left = ms; left > 0; left -= 200) {
            checkCancelled();
            Thread.sleep(200);
        }
    }

    private void checkCancelled() {
        if (cancelled) throw new CancellationException();
    }
}

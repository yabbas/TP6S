package io.github.yabbas.tp6s.print;

import android.annotation.SuppressLint;
import android.bluetooth.BluetoothDevice;
import android.bluetooth.BluetoothSocket;
import android.os.SystemClock;

import io.github.yabbas.tp6s.protocol.FrameReader;
import io.github.yabbas.tp6s.protocol.FrameWriter;
import io.github.yabbas.tp6s.protocol.MonoBitmap;
import io.github.yabbas.tp6s.protocol.PrinterStatus;

import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.UUID;

/** One Bluetooth SPP connection. A reader thread keeps track of the printer's status reports. */
@SuppressLint("MissingPermission")   // PrintTask checks before connecting
final class PrinterConnection implements Closeable {
    private static final UUID SPP = UUID.fromString("00001101-0000-1000-8000-00805F9B34FB");
    private static final int SLICE = 16 * 1024;
    private static final long SILENCE_MEANS_DONE_MS = 10_000;

    private final BluetoothSocket socket;
    private final FrameWriter writer = new FrameWriter();
    private final Object lock = new Object();
    private PrinterStatus status;
    private long statusTime;
    private int statusCount;
    private boolean disconnected;

    PrinterConnection(BluetoothDevice device) throws IOException {
        // Same socket type as the official app
        socket = device.createInsecureRfcommSocketToServiceRecord(SPP);
    }

    /** Blocks until connected. close() from another thread aborts it. */
    void connect() throws IOException {
        socket.connect();
        Thread t = new Thread(this::readLoop, "TP6-S reader");
        t.setDaemon(true);
        t.start();
    }

    private void readLoop() {
        FrameReader reader = new FrameReader();
        byte[] buf = new byte[1024];
        try {
            InputStream in = socket.getInputStream();
            for (int n; (n = in.read(buf)) >= 0; ) {
                for (PrinterStatus s : reader.feed(buf, n)) {
                    synchronized (lock) {
                        status = s;
                        statusTime = SystemClock.elapsedRealtime();
                        statusCount++;
                        lock.notifyAll();
                    }
                }
            }
        } catch (IOException ignored) {
            // reported through "disconnected"
        }
        synchronized (lock) {
            disconnected = true;
            lock.notifyAll();
        }
    }

    /** Asks for a status report. Returns null if none arrives in time. */
    PrinterStatus queryStatus(long timeoutMs) throws IOException, InterruptedException {
        int before;
        synchronized (lock) { before = statusCount; }
        OutputStream out = socket.getOutputStream();
        out.write(writer.statusQuery());
        out.flush();
        long deadline = SystemClock.elapsedRealtime() + timeoutMs;
        synchronized (lock) {
            while (statusCount == before) {
                if (disconnected) throw new IOException("The printer disconnected");
                long left = deadline - SystemClock.elapsedRealtime();
                if (left <= 0) return null;
                lock.wait(left);
            }
            return status;
        }
    }

    void sendPage(MonoBitmap page, int density) throws IOException {
        byte[] bytes = writer.page(page, density);
        OutputStream out = socket.getOutputStream();
        for (int pos = 0; pos < bytes.length; ) {
            synchronized (lock) {
                if (status != null && status.hasError() && SystemClock.elapsedRealtime() - statusTime < 3000)
                    throw new IOException("Printer stopped: " + status.problems());
            }
            int end = FrameWriter.sliceEnd(bytes, pos, SLICE);
            out.write(bytes, pos, end - pos);
            pos = end;
        }
        out.flush();
    }

    /** Waits for the end of printing. Closing the socket earlier could drop data that is still in transit. */
    void waitUntilIdle(long timeoutMs) throws IOException, InterruptedException {
        long now = SystemClock.elapsedRealtime(), deadline = now + timeoutMs, lastAnswer = now;
        while (now < deadline) {
            PrinterStatus s = queryStatus(2000);
            now = SystemClock.elapsedRealtime();
            if (s != null) {
                if (s.hasError()) throw new IOException("Printer stopped: " + s.problems());
                if (!s.printing()) return;
                lastAnswer = now;
                Thread.sleep(700);
            } else if (now - lastAnswer > SILENCE_MEANS_DONE_MS) {
                return;
            }
        }
        throw new IOException("The printer did not report that it finished");
    }

    @Override
    public void close() {
        try { socket.close(); } catch (IOException ignored) { }
    }
}

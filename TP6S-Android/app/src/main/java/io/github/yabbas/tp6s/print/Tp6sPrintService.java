package io.github.yabbas.tp6s.print;

import android.graphics.pdf.PdfRenderer;
import android.os.Handler;
import android.os.Looper;
import android.os.ParcelFileDescriptor;
import android.print.PrintJobId;
import android.printservice.PrintJob;
import android.printservice.PrintService;
import android.printservice.PrinterDiscoverySession;
import android.util.Log;

import io.github.yabbas.tp6s.imaging.Bitmaps;
import io.github.yabbas.tp6s.imaging.GrayImage;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.CancellationException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;

/** Makes the TP6-S available in the system print dialog. PrintJob may only be used on the main thread. */
public final class Tp6sPrintService extends PrintService {
    private static final String TAG = "TP6S";
    private static final long WAIT_MS = TimeUnit.MINUTES.toMillis(10);

    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private final Map<PrintJobId, PrintTask> tasks = new HashMap<>();   // main thread only

    @Override
    protected PrinterDiscoverySession onCreatePrinterDiscoverySession() {
        return new DiscoverySession(this);
    }

    @Override
    protected void onPrintJobQueued(PrintJob job) {
        ParcelFileDescriptor data = job.getDocument().getData();
        if (data == null || job.getInfo().getPrinterId() == null) {
            job.fail("The document could not be read");
            return;
        }
        String address = job.getInfo().getPrinterId().getLocalId();
        int copies = Math.max(1, job.getInfo().getCopies());
        PrintTask task = new PrintTask(this, address, WAIT_MS, new PrintTask.Listener() {
            @Override public void onWaiting(String reason) {
                main.post(() -> {
                    if (job.isStarted()) job.block(reason);
                    else if (job.isBlocked()) job.setStatus(reason);
                });
            }
            @Override public void onPrinting() {
                main.post(() -> { if (job.isBlocked()) job.start(); });
            }
        });
        PrintJobId id = job.getId();
        tasks.put(id, task);
        worker.execute(() -> run(job, id, task, data, copies));
    }

    @Override
    protected void onRequestCancelPrintJob(PrintJob job) {
        PrintTask task = tasks.remove(job.getId());
        if (task != null) task.cancel();
        job.cancel();
    }

    @Override
    public void onDestroy() {
        for (PrintTask t : tasks.values()) t.cancel();
        worker.shutdown();
        super.onDestroy();
    }

    private void run(PrintJob job, PrintJobId id, PrintTask task, ParcelFileDescriptor data, int copies) {
        String error = null;
        File pdf = null;
        try (InputStream in = new ParcelFileDescriptor.AutoCloseInputStream(data)) {
            if (task.isCancelled()) return;
            main.post(() -> { if (job.isQueued()) job.start(); });
            pdf = File.createTempFile("job", ".pdf", getCacheDir());   // PdfRenderer needs a seekable file
            try (FileOutputStream out = new FileOutputStream(pdf)) {
                byte[] buf = new byte[64 * 1024];
                for (int n; (n = in.read(buf)) >= 0; ) out.write(buf, 0, n);
            }
            printPdf(task, pdf, copies);
        } catch (CancellationException e) {
            return;                                                    // already marked as cancelled
        } catch (Exception | OutOfMemoryError e) {
            Log.e(TAG, "Print job failed", e);
            error = e.getMessage() != null ? e.getMessage() : e.toString();
        } finally {
            if (pdf != null && !pdf.delete()) Log.w(TAG, "Could not delete " + pdf);
        }
        String result = error;
        main.post(() -> {
            tasks.remove(id);
            if (result != null) {
                job.fail(result);
                return;
            }
            if (job.isBlocked()) job.start();
            job.complete();
        });
    }

    private static void printPdf(PrintTask task, File pdf, int copies) throws IOException, InterruptedException {
        try (ParcelFileDescriptor fd = ParcelFileDescriptor.open(pdf, ParcelFileDescriptor.MODE_READ_ONLY);
             PdfRenderer renderer = new PdfRenderer(fd)) {
            task.print(new PrintTask.Pages() {
                @Override public int count() { return renderer.getPageCount(); }
                @Override public GrayImage render(int index) {
                    try (PdfRenderer.Page page = renderer.openPage(index)) {
                        return Bitmaps.renderPage(page);
                    }
                }
            }, copies);
        }
    }
}

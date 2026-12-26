package io.github.yabbas.tp6s.print;

import android.bluetooth.BluetoothDevice;
import android.print.PrintAttributes;
import android.print.PrintAttributes.Margins;
import android.print.PrintAttributes.MediaSize;
import android.print.PrintAttributes.Resolution;
import android.print.PrinterCapabilitiesInfo;
import android.print.PrinterId;
import android.print.PrinterInfo;
import android.printservice.PrintService;
import android.printservice.PrinterDiscoverySession;

import io.github.yabbas.tp6s.R;
import io.github.yabbas.tp6s.protocol.Protocol;

import java.util.ArrayList;
import java.util.List;

/** Lists the usable printers and what they can do. */
final class DiscoverySession extends PrinterDiscoverySession {
    private static final String SETUP_ID = "setup";
    private static final int[] ROLL_LENGTHS_MM = {60, 80, 100, 150, 200, 300, 500};
    private static final int DEFAULT_LENGTH_MM = 100;
    /** (57 mm paper - 576 dots at 300 dpi) / 2, in thousandths of an inch. */
    private static final int SIDE_MARGIN_MILS = 162;

    private final PrintService service;

    DiscoverySession(PrintService service) { this.service = service; }

    private void refresh() {
        List<PrinterInfo> found = new ArrayList<>();
        for (BluetoothDevice d : Printers.available(service)) {
            PrinterId id = service.generatePrinterId(d.getAddress());
            found.add(new PrinterInfo.Builder(id, Printers.label(service, d), PrinterInfo.STATUS_IDLE)
                    .setIconResourceId(R.drawable.ic_launcher)
                    .setCapabilities(capabilities(id))
                    .build());
        }
        if (found.isEmpty()) {
            // Without this entry the print dialog would give no hint about what is missing.
            PrinterId setup = service.generatePrinterId(SETUP_ID);
            found.add(new PrinterInfo.Builder(setup, "TP6-S", PrinterInfo.STATUS_UNAVAILABLE)
                    .setIconResourceId(R.drawable.ic_launcher)
                    .setDescription(service.getString(R.string.setup_needed))
                    .build());
        }
        List<PrinterId> gone = new ArrayList<>();
        for (PrinterInfo old : getPrinters()) {
            boolean keep = false;
            for (PrinterInfo f : found) keep |= f.getId().equals(old.getId());
            if (!keep) gone.add(old.getId());
        }
        removePrinters(gone);
        addPrinters(found);
    }

    static PrinterCapabilitiesInfo capabilities(PrinterId id) {
        PrinterCapabilitiesInfo.Builder b = new PrinterCapabilitiesInfo.Builder(id);
        for (int mm : ROLL_LENGTHS_MM)
            b.addMediaSize(new MediaSize("roll_57x" + mm, "57 × " + mm + " mm", mils(57), mils(mm)),
                    mm == DEFAULT_LENGTH_MM);
        // The print dialog starts with A4 or Letter and keeps it if the printer offers exactly that size, which
        // would shrink every page by default. Sizes that differ by 0.001 inch let the roll size be the default.
        b.addMediaSize(new MediaSize("fit_a4", "A4, scaled to fit", 8269, 11691), false);
        b.addMediaSize(new MediaSize("fit_letter", "Letter, scaled to fit", 8501, 11001), false);
        b.addMediaSize(new MediaSize("fit_a6", "A6, scaled to fit", 4131, 5831), false);
        b.addMediaSize(new MediaSize("fit_4x6", "4 × 6 in, scaled to fit", 4001, 6001), false);
        return b.addResolution(new Resolution("300dpi", "300 dpi", Protocol.DPI, Protocol.DPI), true)
                .setColorModes(PrintAttributes.COLOR_MODE_MONOCHROME, PrintAttributes.COLOR_MODE_MONOCHROME)
                .setMinMargins(new Margins(SIDE_MARGIN_MILS, 0, SIDE_MARGIN_MILS, 0))
                .build();
    }

    private static int mils(int mm) { return Math.round(mm / 25.4f * 1000); }

    @Override public void onStartPrinterDiscovery(List<PrinterId> priorityList) { refresh(); }
    @Override public void onStopPrinterDiscovery() { }
    @Override public void onValidatePrinters(List<PrinterId> printerIds) { refresh(); }
    @Override public void onStartPrinterStateTracking(PrinterId printerId) { refresh(); }
    @Override public void onStopPrinterStateTracking(PrinterId printerId) { }
    @Override public void onDestroy() { }
}

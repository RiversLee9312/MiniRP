package com.minichat.app.qa.prootprobe;

import android.app.Activity;
import android.content.*;
import android.os.*;
import android.widget.TextView;
import java.io.*;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;

public final class ProbeActivity extends Activity {
    private final ArrayList<ServiceConnection> connections = new ArrayList<>();
    private final String[] results = new String[2];
    private final int[] uids = new int[2];
    private boolean finished;
    private File testRoot;
    private File marker;
    private File copied;
    private String packaged;
    private String regular;
    private String proot;
    private final Messenger responses = new Messenger(new Handler(Looper.getMainLooper(), message -> {
        Bundle response = message.getData();
        int index = response.getInt("index");
        if (index >= 0 && index < 2) {
            results[index] = response.getString("result");
            uids[index] = response.getInt("uid");
            if (results[0] != null && results[1] != null) finishProbe("complete");
        }
        return true;
    }));

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        TextView view = new TextView(this);
        view.setText("Synthetic Android process isolation capability check");
        setContentView(view);
        try {
            testRoot = new File(getFilesDir(), "capability-probe-" + System.nanoTime());
            if (!testRoot.mkdirs() && !testRoot.isDirectory()) throw new IOException("probe directory");
            marker = new File(testRoot, "synthetic-marker");
            Files.write(marker.toPath(), "fixture".getBytes(java.nio.charset.StandardCharsets.UTF_8));
            packaged = new File(getApplicationInfo().nativeLibraryDir, "libprobeexec.so").getPath();
            copied = new File(testRoot, "copied-elf");
            Files.copy(new File(packaged).toPath(), copied.toPath(), StandardCopyOption.REPLACE_EXISTING);
            if (!copied.setExecutable(true, true)) throw new IOException("fixture execute mode");
            new Thread(() -> {
                try (ParcelFileDescriptor fd = ParcelFileDescriptor.open(marker, ParcelFileDescriptor.MODE_READ_ONLY)) {
                    regular = Capabilities.probe(marker.getPath(), new File(testRoot, "ordinary-dir").getPath(), packaged, copied.getPath(), fd.getFd());
                    proot=ProotRun.prepare(this,testRoot);
                    if (proot.startsWith("extract_ok")) {
                        ProotRun run = new ProotRun(this,new File(testRoot,"rootfs"),new File(testRoot,"work-a"),new File(testRoot,"proot-tmp"));
                        proot += " " + run.ordinary(this,testRoot);
                    }
                    runOnUiThread(() -> { startInstance(0); startInstance(1); if (results[0] != null && results[1] != null) finishProbe("complete"); });
                } catch (Throwable error) {
                    regular = "probe_error=" + error.getClass().getSimpleName();
                    runOnUiThread(() -> finishProbe("ordinary_probe_failed"));
                }
            }).start();
            new Handler(Looper.getMainLooper()).postDelayed(() -> finishProbe("timeout"), 120000L);
        } catch (Throwable error) {
            regular = "setup_error=" + error.getClass().getSimpleName();
            finishProbe("setup_failed");
        }
    }

    private void startInstance(int index) {
        ServiceConnection connection = new ServiceConnection() {
            @Override public void onServiceConnected(ComponentName name, IBinder binder) {
                try (ParcelFileDescriptor fd = ParcelFileDescriptor.open(marker, ParcelFileDescriptor.MODE_READ_ONLY)) {
                    Message request = Message.obtain(null, 1);
                    Bundle bundle = new Bundle();
                    bundle.putInt("index", index);
                    bundle.putParcelable("fd", fd);
                    bundle.putString("marker", marker.getPath());
                    bundle.putString("directory", new File(testRoot, "isolated-dir-" + index).getPath());
                    bundle.putString("packaged", packaged);
                    bundle.putString("copied", copied.getPath());
                    bundle.putString("root", new File(testRoot,"rootfs").getPath());
                    bundle.putString("workspace",new File(testRoot,"work-"+(index==0?"a":"b")).getPath());
                    bundle.putString("tmp",new File(testRoot,"proot-tmp").getPath());
                    request.setData(bundle);
                    request.replyTo = responses;
                    new Messenger(binder).send(request);
                } catch (Throwable error) {
                    results[index] = "binder_error=" + error.getClass().getSimpleName();
                    if (results[0] != null && results[1] != null) finishProbe("complete");
                }
            }
            @Override public void onServiceDisconnected(ComponentName name) { }
        };
        try {
            if (bindIsolatedService(new Intent(this, ProbeService.class), Context.BIND_AUTO_CREATE,
                    "workspace" + index, getMainExecutor(), connection)) connections.add(connection);
            else results[index] = "bind_rejected";
        } catch (Throwable error) { results[index] = "bind_error=" + error.getClass().getSimpleName(); }
    }

    private void finishProbe(String state) {
        if (finished) return;
        finished = true;
        for (ServiceConnection connection : connections) {
            try { unbindService(connection); } catch (Exception ignored) { }
        }
        try (PrintWriter output = new PrintWriter(new File(getFilesDir(), "capability-report.txt"))) {
            output.println("state=" + state);
            output.println("regular=" + regular);
            output.println("ordinary_proot=" + proot);
            output.println("isolated0=" + results[0]);
            output.println("isolated1=" + results[1]);
            output.println("distinct_isolated_uids=" + (uids[0] != 0 && uids[1] != 0 && uids[0] != uids[1]
                && uids[0] != android.os.Process.myUid() && uids[1] != android.os.Process.myUid()));
        } catch (IOException error) { }
        finish();
    }
}

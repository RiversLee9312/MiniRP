package com.minichat.app.qa.prootprobe;

import android.app.Activity;
import android.app.ActivityManager;
import android.content.Context;
import android.content.Intent;
import android.os.Bundle;
import android.widget.TextView;
import java.io.File;
import java.nio.file.Files;

/** Explicit, self-package-only reset test for synthetic QA companion data. */
public final class ResetProbeActivity extends Activity {
    private TextView status;
    private File scratch;
    private static final String PACKAGE = "com.minichat.app.qa.prootprobe";
    private static final String CONFIRM = "clear-synthetic-probe";

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        status=new TextView(this);
        setContentView(status);
        scratch=new File(getFilesDir(),"reset-probe");
        handle(getIntent());
    }

    @Override public void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        handle(intent);
    }

    private void handle(Intent intent) {
        if (!PACKAGE.equals(getPackageName())) { status.setText("Unexpected package"); return; }
        String step=intent.getStringExtra("step");
        if ("prepare-synthetic-reset".equals(step)) {
            try {
                if (!scratch.mkdir()) throw new IllegalStateException("Use a fresh probe only.");
                Files.writeString(new File(scratch,"fixture").toPath(),"synthetic");
                String lib=getApplicationInfo().nativeLibraryDir;
                new ProcessBuilder(lib+"/libproot_group.so",new File(scratch,"child.pid").getPath(),"reset",
                    lib+"/libreset_child.so",new File(scratch,"late-marker").getPath()).start();
                status.setText("Synthetic reset prepared. Verify own child PID, then explicitly confirm clear.");
            } catch (Exception failure) { status.setText("Preparation failed: " + failure.getClass().getSimpleName()); }
        } else if ("clear-synthetic-reset".equals(step) && CONFIRM.equals(intent.getStringExtra("confirm"))
                && new File(scratch,"fixture").isFile() && new File(scratch,"child.pid").isFile()) {
            ActivityManager manager = (ActivityManager)getSystemService(Context.ACTIVITY_SERVICE);
            // This public API erases ONLY this explicitly named synthetic test
            // package's own data. Never use it as a task/command cancellation.
            boolean requested=manager.clearApplicationUserData();
            if (!requested) status.setText("Operating system refused reset");
        } else {
            status.setText("No synthetic reset requested");
        }
    }
}

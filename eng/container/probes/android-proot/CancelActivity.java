package com.minichat.app.qa.prootprobe;

import android.app.Activity;
import android.os.*;
import android.system.Os;
import android.system.OsConstants;
import android.widget.TextView;
import java.io.*;
import java.nio.file.Files;
import java.util.*;
import java.util.concurrent.TimeUnit;

public final class CancelActivity extends Activity {
    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        TextView view=new TextView(this); view.setText("Synthetic PRoot cancellation check"); setContentView(view);
        new Thread(() -> {
            try (PrintWriter report=new PrintWriter(new File(getFilesDir(),"cancel-report.txt"))) {
                File[] inputs=getFilesDir().listFiles(dir -> dir.getName().startsWith("capability-probe-") && new File(dir,"work-a/test.sqlite").isFile());
                if(inputs==null||inputs.length==0) throw new IOException("missing synthetic input");
                Arrays.sort(inputs,Comparator.comparingLong(File::lastModified).reversed());
                File root=new File(inputs[0],"rootfs");
                File scratch=new File(getFilesDir(),"cancel-probe-"+System.nanoTime());
                if (!scratch.mkdir()) throw new IOException("scratch directory");
                File workspace=new File(scratch,"workspace"),temp=new File(scratch,"tmp");
                if (!workspace.mkdir() || !temp.mkdir()) throw new IOException("scratch subdirectories");
                ProotRun run=new ProotRun(this,root,workspace,temp);
                report.println("group="+cancel(run,workspace,temp,"group",false,false)); report.flush();
                report.println("detached_inherited_mask="+cancel(run,workspace,temp,"detached-inherited",true,false)); report.flush();
                report.println("detached_reset_mask="+cancel(run,workspace,temp,"detached-reset",true,true)); report.flush();
                report.println("complete");
            } catch(Throwable error) {
                try (FileWriter writer=new FileWriter(new File(getFilesDir(),"cancel-report.txt"),true)) {
                    writer.write("error="+error.getClass().getSimpleName()+"\n");
                } catch(IOException ignored) { }
            } finally { runOnUiThread(this::finish); }
        }).start();
    }

    private static String signalStatus(int pid) {
        try {
            for (String line : Files.readAllLines(java.nio.file.Paths.get("/proc/"+pid+"/status"))) {
                if (line.startsWith("SigBlk:")) {
                    long mask=Long.parseUnsignedLong(line.substring(7).trim(),16);
                    return "trace_quit_blocked="+((mask&(1L<<(OsConstants.SIGQUIT-1)))!=0)+
                        " trace_term_blocked="+((mask&(1L<<(OsConstants.SIGTERM-1)))!=0);
                }
            }
        } catch (Exception ignored) { }
        return "trace_mask_unavailable";
    }

    private static String cancel(ProotRun run, File workspace, File temp, String name, boolean detached, boolean resetMask) throws Exception {
        String sequence="printf committed > /workspace/"+name+".saved; printf ready > /workspace/"+name+".ready; sleep 4; printf late > /workspace/"+name+".late";
        String command=detached ? "/bin/busybox setsid /bin/sh -c '"+sequence+"' & wait" : sequence;
        File pidFile=new File(temp,name+".pid");
        java.lang.Process child=run.groupProcess(command,pidFile,resetMask);
        long started=SystemClock.elapsedRealtime();
        File ready=new File(workspace,name+".ready");
        while ((!ready.isFile() || !pidFile.isFile()) && child.isAlive() && SystemClock.elapsedRealtime()-started < 4000) Thread.sleep(50);
        List<String> launcherReport=pidFile.isFile()?Files.readAllLines(pidFile.toPath()):List.of();
        int pid=launcherReport.isEmpty()?0:Integer.parseInt(launcherReport.get(0));
        if (!ready.isFile() || !child.isAlive() || !Capabilities.ownsGroup(pid)) {
            if (child.isAlive() && pid>1 && Capabilities.ownsGroup(pid)) { Os.kill(pid, OsConstants.SIGQUIT); child.waitFor(3,TimeUnit.SECONDS); }
            return "setup_failed ready="+ready.isFile()+" exited="+!child.isAlive();
        }
        String signalInfo=String.join(" ",launcherReport.subList(1,launcherReport.size()))+" "+signalStatus(pid);
        long cancelAt=SystemClock.elapsedRealtime();
        Os.kill(detached?pid:-pid,detached?OsConstants.SIGQUIT:OsConstants.SIGTERM);
        boolean exited=child.waitFor(2,TimeUnit.SECONDS);
        boolean fallback=false;
        if (!exited && child.isAlive()) { fallback=true; Os.kill(pid,OsConstants.SIGQUIT); exited=child.waitFor(2,TimeUnit.SECONDS); }
        if (!exited && child.isAlive() && Capabilities.ownsGroup(pid)) { Os.kill(-pid,OsConstants.SIGKILL); child.waitFor(2,TimeUnit.SECONDS); }
        long elapsed=SystemClock.elapsedRealtime()-cancelAt;
        Thread.sleep(4300);
        boolean committed=Files.readString(new File(workspace,name+".saved").toPath()).equals("committed");
        return signalInfo+" exited="+!child.isAlive()+" ms="+elapsed+" fallback="+fallback+" committed_preserved="+committed+
            " delayed_write_absent="+!new File(workspace,name+".late").exists();
    }
}

package com.minichat.app.qa.prootprobe;

import android.content.Context;
import android.os.SystemClock;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.*;
import java.util.concurrent.TimeUnit;

final class ProotRun {
    private record Outcome(int exit, long milliseconds, String output) {
        boolean marker(String text) { return exit == 0 && output.contains(text); }
        String summary(String text) { return "exit=" + exit + " ms=" + milliseconds + " marker=" + marker(text); }
        String errorKind() {
            String low=output.toLowerCase(Locale.ROOT);
            if (low.contains("rootfs") || low.contains("root file system") || low.contains("canonicalize")) return "rootfs-path";
            if (low.contains("permission denied") || low.contains("operation not permitted")) return "permission";
            if (low.contains("temporary") || low.contains("proot_tmp_dir")) return "temporary-storage";
            if (low.contains("no such file")) return "missing-path";
            if (low.contains("cannot link executable") || low.contains("library") && low.contains("not found")) return "dynamic-loader";
            return exit == 0 ? "none" : "other";
        }
    }

    private final String lib;
    private final File root;
    private final File workspace;
    private final File temp;

    ProotRun(Context context, File root, File workspace, File temp) {
        lib=context.getApplicationInfo().nativeLibraryDir;
        this.root=root;
        this.workspace=workspace;
        this.temp=temp;
    }

    static String prepare(Context context, File dir) throws Exception {
        long start=SystemClock.elapsedRealtime();
        File archive=new File(dir,"rootfs.tar.gz"), root=new File(dir,"rootfs");
        if (!root.mkdir()) throw new IOException("create rootfs directory");
        try (InputStream input=context.getAssets().open("rootfs.tar.gz"); OutputStream output=new FileOutputStream(archive)) {
            input.transferTo(output);
        }
        Outcome extract=run(List.of("/system/bin/tar","-xzf",archive.getPath(),"-C",root.getPath()), null, 45);
        if (extract.exit != 0 || !Files.exists(new File(root,"bin/sh").toPath(),java.nio.file.LinkOption.NOFOLLOW_LINKS)) {
            return "extract_failed " + extract.summary("unused") + " category=" + extract.errorKind();
        }
        if (!new File(dir,"work-a").mkdir() || !new File(dir,"work-b").mkdir() || !new File(dir,"proot-tmp").mkdir())
            throw new IOException("create synthetic directories");
        return "extract_ok ms=" + (SystemClock.elapsedRealtime()-start);
    }

    String version() throws Exception {
        Outcome o=run(List.of(lib+"/libproot.so","--version"),env(),8);
        return "version " + o.summary("5.1.107.105") + " category=" + o.errorKind();
    }

    String isolated() throws Exception {
        Outcome shell=shell("printf isolate_fixture",8);
        return version() + " isolated_shell " + shell.summary("isolate_fixture") + " category=" + shell.errorKind();
    }

    String ordinary(Context context, File dir) throws Exception {
        StringBuilder report=new StringBuilder(version());
        Outcome sh=shell("set -e; test \"$(uname -m)\" = aarch64; test \"$(id -u)\" = 1000; test \"$(id -g)\" = 1000; printf fixture >/workspace/checkpoint; test \"$(cat /workspace/checkpoint)\" = fixture; printf SHELL_OK",12);
        report.append(" shell ").append(sh.summary("SHELL_OK")).append(" category=").append(sh.errorKind());
        if (!sh.marker("SHELL_OK")) return report.toString();
        Outcome python=shell("python3 -B -c 'import asyncio,sqlite3,ssl,zipfile,pip,csv; db=sqlite3.connect(\"/workspace/test.sqlite\"); db.execute(\"create table fixture(value text)\"); db.execute(\"insert into fixture values (?)\",(\"persisted\",)); db.commit(); db.close(); print(\"SQLITE_OK\")'",15);
        report.append(" python_sqlite ").append(python.summary("SQLITE_OK")).append(" category=").append(python.errorKind());
        Outcome reopen=shell("python3 -B -c 'import sqlite3; db=sqlite3.connect(\"/workspace/test.sqlite\"); assert db.execute(\"select value from fixture\").fetchone()[0]==\"persisted\"; print(\"REOPEN_OK\")'",12);
        report.append(" reopen ").append(reopen.summary("REOPEN_OK")).append(" category=").append(reopen.errorKind());
        ProotRun other=new ProotRun(context,root,new File(dir,"work-b"),temp);
        Outcome branch=other.shell("test ! -e /workspace/checkpoint && printf distinct >/workspace/checkpoint && printf OTHER_OK",12);
        report.append(" logical_other ").append(branch.summary("OTHER_OK"));
        report.append(" first_unchanged=").append(Files.readString(new File(workspace,"checkpoint").toPath()).equals("fixture"));
        report.append(" both_accessible_to_companion=").append(new File(dir,"work-b/checkpoint").canRead() && new File(workspace,"checkpoint").canRead());
        long cancelStart=SystemClock.elapsedRealtime();
        Process child=start(arguments("sleep 4; printf late >/workspace/late-marker"),env());
        Thread.sleep(500);
        child.destroy();
        boolean cancelled=child.waitFor(3,TimeUnit.SECONDS);
        if (!cancelled) { child.destroyForcibly(); child.waitFor(2,TimeUnit.SECONDS); }
        long stopped=SystemClock.elapsedRealtime()-cancelStart;
        Thread.sleep(4200);
        report.append(" cancellation_exit=").append(!child.isAlive()).append(" ms=").append(stopped)
              .append(" descendant_write_absent=").append(!new File(workspace,"late-marker").exists());
        return report.toString();
    }

    private Outcome shell(String command, long limit) throws Exception { return run(arguments(command),env(),limit); }
    Process groupProcess(String command, File pidFile, boolean resetMask) throws IOException {
        ArrayList<String> args=new ArrayList<>();
        args.add(lib+"/libproot_group.so");
        args.add(pidFile.getPath());
        args.add(resetMask?"reset":"inherit");
        args.addAll(arguments(command));
        return start(args,env());
    }
    private List<String> arguments(String command) {
        return List.of(lib+"/libproot.so","--kill-on-exit","-r",root.getPath(),"-i","1000:1000","-w","/workspace",
            "-b",workspace.getPath()+":/workspace","-b","/dev/null:/dev/null","-b","/dev/zero:/dev/zero","-b","/dev/urandom:/dev/urandom",
            "/bin/sh","-c",command);
    }
    private Map<String,String> env() {
        return Map.of("PROOT_LOADER",lib+"/libproot_loader.so","PROOT_TMP_DIR",temp.getPath(),
            "PATH","/usr/bin:/bin","HOME","/workspace","TMPDIR","/tmp","LANG","C.UTF-8");
    }
    private static Process start(List<String> args, Map<String,String> env) throws IOException {
        ProcessBuilder builder=new ProcessBuilder(args).redirectErrorStream(true);
        if (env!=null) { builder.environment().clear(); builder.environment().putAll(env); }
        return builder.start();
    }
    private static Outcome run(List<String> args,Map<String,String> environment,long seconds) throws Exception {
        long start=SystemClock.elapsedRealtime();
        Process process=start(args,environment);
        ByteArrayOutputStream captured=new ByteArrayOutputStream();
        Thread reader=new Thread(() -> {
            try (InputStream stream=process.getInputStream()) {
                byte[] buffer=new byte[4096];
                int count;
                while ((count=stream.read(buffer))>=0) {
                    int remaining=65536-captured.size();
                    if (remaining>0) captured.write(buffer,0,Math.min(count,remaining));
                }
            } catch(IOException ignored) { }
        });
        reader.start();
        boolean done=process.waitFor(seconds,TimeUnit.SECONDS);
        if (!done) { process.destroy(); if (!process.waitFor(2,TimeUnit.SECONDS)) process.destroyForcibly(); process.waitFor(2,TimeUnit.SECONDS); }
        reader.join(2000);
        return new Outcome(done && !process.isAlive() ? process.exitValue() : 124,SystemClock.elapsedRealtime()-start,
            captured.toString(StandardCharsets.UTF_8));
    }
}

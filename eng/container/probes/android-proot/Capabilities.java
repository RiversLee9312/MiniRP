package com.minichat.app.qa.prootprobe;

final class Capabilities {
    static { System.loadLibrary("isolationprobe"); }
    static native String probe(String marker, String directory, String packaged, String copied, int fd);
    static native boolean ownsGroup(int pid);
}

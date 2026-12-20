package com.minichat.app.qa.prootprobe;

import android.app.Service;
import android.content.Intent;
import android.os.*;
import java.io.File;

public final class ProbeService extends Service {
    private final Messenger inbox = new Messenger(new Handler(Looper.getMainLooper(), message -> {
        Bundle request = message.getData();
        ParcelFileDescriptor fd = request.getParcelable("fd", ParcelFileDescriptor.class);
        Bundle result = new Bundle();
        result.putInt("uid", android.os.Process.myUid());
        result.putInt("index", request.getInt("index"));
        try {
            String capabilities=Capabilities.probe(request.getString("marker"), request.getString("directory"),
                    request.getString("packaged"), request.getString("copied"), fd.getFd());
            ProotRun run = new ProotRun(this,new File(request.getString("root")),new File(request.getString("workspace")),new File(request.getString("tmp")));
            result.putString("result", capabilities + " " + run.isolated());
        } catch (Throwable error) {
            result.putString("result", "probe_error=" + error.getClass().getSimpleName());
        } finally {
            try { fd.close(); } catch (Exception ignored) { }
        }
        Message answer = Message.obtain(null, 1);
        answer.setData(result);
        try { message.replyTo.send(answer); } catch (RemoteException ignored) { }
        return true;
    }));

    @Override public IBinder onBind(Intent intent) { return inbox.getBinder(); }
}

package io.github.zvonilka.app;

import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.os.Build;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.security.MessageDigest;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Обновление приложения со своего сервера. Страница говорит «пора» и какая у файла контрольная сумма, адрес зашит здесь.
 * Подпись проверяет сам Android: файл, подписанный не нашим ключом, поверх звонилки не встанет.
 */
public class Updater extends BroadcastReceiver {
    private static final String URL_APK = "https://94-159-96-240.sslip.io/app/zvonilka.apk";
    private static final int MAX = 60 << 20;
    private static final AtomicBoolean busy = new AtomicBoolean();

    static void start(Context ctx, String sha256) {
        if (!busy.compareAndSet(false, true)) return;
        Context app = ctx.getApplicationContext();
        new Thread(() -> {
            File f = new File(app.getCacheDir(), "update.apk");
            try {
                download(f, sha256);
                state("install", 0);
                install(app, f);
            } catch (Exception e) {
                state("error", 0);
            } finally {
                f.delete();
                busy.set(false);
            }
        }, "zv-update").start();
    }

    private static void download(File f, String sha256) throws Exception {
        HttpURLConnection c = (HttpURLConnection) new URL(URL_APK + "?" + sha256.substring(0, 8)).openConnection();
        c.setConnectTimeout(15000);
        c.setReadTimeout(30000);
        try {
            if (c.getResponseCode() != 200) throw new IOException("код " + c.getResponseCode());
            int total = c.getContentLength(), n = 0, shown = -1;
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            try (InputStream in = c.getInputStream(); OutputStream out = new FileOutputStream(f)) {
                byte[] b = new byte[32768];
                for (int k; (k = in.read(b)) > 0; ) {
                    out.write(b, 0, k);
                    md.update(b, 0, k);
                    n += k;
                    if (n > MAX) throw new IOException("слишком большой");
                    int pct = total > 0 ? (int) (n * 100L / total) : 0;
                    if (pct != shown) state("load", shown = pct);
                }
            }
            StringBuilder hex = new StringBuilder();
            for (byte x : md.digest()) hex.append(String.format("%02x", x));
            if (!hex.toString().equals(sha256)) throw new IOException("файл повреждён");
        } finally {
            c.disconnect();
        }
    }

    private static void install(Context app, File f) throws IOException {
        PackageInstaller pi = app.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams p = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        p.setAppPackageName(app.getPackageName());
        p.setSize(f.length());
        // Android 12 и новее: если телефон не против, обновиться без вопроса.
        if (Build.VERSION.SDK_INT >= 31) p.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED);
        int id = pi.createSession(p);
        try (PackageInstaller.Session s = pi.openSession(id)) {
            try (InputStream in = new FileInputStream(f); OutputStream out = s.openWrite("zvonilka", 0, f.length())) {
                byte[] b = new byte[65536];
                for (int k; (k = in.read(b)) > 0; ) out.write(b, 0, k);
                s.fsync(out);
            }
            int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
            s.commit(PendingIntent.getBroadcast(app, id, new Intent(app, Updater.class), flags).getIntentSender());
        } catch (IOException | RuntimeException e) {
            pi.abandonSession(id);
            throw e;
        }
    }

    /** Ответ установщика: спросить человека, отказ или готово (тогда приложение уже перезапускается). */
    @Override public void onReceive(Context ctx, Intent i) {
        int st = i.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        if (st == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent ask = i.getParcelableExtra(Intent.EXTRA_INTENT);
            try {
                if (ask != null) ctx.startActivity(ask.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
                state("ask", 0);
            } catch (Exception e) {
                state("error", 0);
            }
        } else if (st != PackageInstaller.STATUS_SUCCESS) {
            state(st == PackageInstaller.STATUS_FAILURE_ABORTED ? "cancel" : "error", 0);
        }
    }

    private static void state(String s, int pct) {
        MainActivity.runJs("window.zvApp && zvApp.updateState && zvApp.updateState('" + s + "', " + pct + ")");
    }
}

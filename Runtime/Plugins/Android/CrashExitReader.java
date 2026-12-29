package com.crashreporting;

import android.app.ActivityManager;
import android.app.ApplicationExitInfo;
import android.content.Context;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.Process;
import android.util.Log;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.PrintWriter;
import java.io.StringWriter;
import java.nio.charset.StandardCharsets;
import java.util.List;

/**
 * The Android half of the crash reporter (AndroidExitReader.cs). It only copies what Android knows into files; the C#
 * side decides what was a crash and reads the traces. Called by name: Editor/ProguardRule.cs keeps it.
 */
public final class CrashExitReader {
    private static final String TAG = "CrashReporter";
    private static final int MAX_TRACE_BYTES = 8 * 1024 * 1024;
    private static final int MAX_STACK_CHARS = 32 * 1024;

    private static boolean started;
    private static volatile boolean done;

    private CrashExitReader() {
    }

    /** Starts recording uncaught Java exceptions. Returns the folder for the reporter's files (not backed up). */
    public static synchronized String start(Context context) {
        final File directory = new File(context.getNoBackupFilesDir(), "crash-reports");
        directory.mkdirs();

        if (!started) {
            started = true;
            final Thread.UncaughtExceptionHandler next = Thread.getDefaultUncaughtExceptionHandler();

            Thread.setDefaultUncaughtExceptionHandler(new Thread.UncaughtExceptionHandler() {
                @Override
                public void uncaughtException(Thread thread, Throwable error) {
                    writeStack(directory, thread, error);

                    // Crashlytics, Unity and Android itself
                    if (next != null) {
                        next.uncaughtException(thread, error);
                    }
                }
            });
        }

        return directory.getAbsolutePath();
    }

    public static int getProcessId() {
        return Process.myPid();
    }

    /** The build number, or 0. */
    @SuppressWarnings("deprecation")
    public static int getVersionCode(Context context) {
        try {
            return context.getPackageManager().getPackageInfo(context.getPackageName(), 0).versionCode;
        } catch (PackageManager.NameNotFoundException error) {
            return 0;
        }
    }

    public static boolean keepsExitReasons() {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.R;
    }

    public static boolean isDone() {
        return done;
    }

    /** Writes the app's exits after the given time to exits.txt, and the traces of crashes next to it. */
    public static void readExits(final Context context, final String directory, final long since) {
        done = false;

        new Thread("CrashExitReader") {
            @Override
            public void run() {
                try {
                    if (keepsExitReasons()) {
                        Exits.write(context, new File(directory), since);
                    }
                } catch (Throwable error) {
                    Log.w(TAG, "Couldn't read the exit reasons", error);
                } finally {
                    done = true;
                }
            }
        }.start();
    }

    /** Test: an uncaught exception on a thread of its own. */
    public static void crash() {
        new Thread("CrashReporterTest") {
            @Override
            public void run() {
                throw new IllegalStateException("Java crash test");
            }
        }.start();
    }

    /** Test: blocks Android's main thread. Android offers to close the app once the player touches it. */
    public static void freeze() {
        new Handler(Looper.getMainLooper()).post(new Runnable() {
            @Override
            public void run() {
                try {
                    Thread.sleep(60000);
                } catch (InterruptedException error) {
                    Thread.currentThread().interrupt();
                }
            }
        });
    }

    private static void writeStack(File directory, Thread thread, Throwable error) {
        try {
            StringWriter stack = new StringWriter();
            error.printStackTrace(new PrintWriter(stack, true));
            String text = "thread " + thread.getName() + "\n" + stack;

            if (text.length() > MAX_STACK_CHARS) {
                text = text.substring(0, MAX_STACK_CHARS);
            }

            write(new File(directory, "java-crash-" + Process.myPid() + ".txt"), text);
        } catch (Throwable ignored) {
            // The app is crashing: never replace its exception with one from here
        }
    }

    private static void write(File file, String text) throws IOException {
        try (OutputStream output = new FileOutputStream(file)) {
            output.write(text.getBytes(StandardCharsets.UTF_8));
        }
    }

    /** Apart from the rest, so that older Android versions never load a class they don't have. */
    private static final class Exits {
        static void write(Context context, File directory, long since) throws IOException {
            ActivityManager manager = (ActivityManager) context.getSystemService(Context.ACTIVITY_SERVICE);
            List<ApplicationExitInfo> exits = manager.getHistoricalProcessExitReasons(null, 0, 0);
            String mainProcess = context.getApplicationInfo().processName;
            StringBuilder lines = new StringBuilder();

            for (ApplicationExitInfo exit : exits) {
                // Not the processes some SDKs run next to the game
                if (exit.getTimestamp() <= since || !mainProcess.equals(exit.getProcessName())) {
                    continue;
                }

                String description = exit.getDescription();

                lines.append(exit.getPid()).append('\t')
                        .append(exit.getReason()).append('\t')
                        .append(exit.getStatus()).append('\t')
                        .append(exit.getImportance()).append('\t')
                        .append(exit.getTimestamp()).append('\t')
                        .append(Math.max(exit.getPss(), exit.getRss())).append('\t')
                        .append(copyTrace(exit, directory)).append('\t')
                        .append(description == null ? "" : description.replace("\\", "\\\\").replace("\t", " ").replace("\r", "").replace("\n", "\\n"))
                        .append('\n');
            }

            CrashExitReader.write(new File(directory, "exits.txt"), lines.toString());
        }

        private static String copyTrace(ApplicationExitInfo exit, File directory) {
            int reason = exit.getReason();

            if (reason != ApplicationExitInfo.REASON_CRASH_NATIVE && reason != ApplicationExitInfo.REASON_ANR) {
                return "";
            }

            // Null when the phone didn't keep one: always for native crashes on Android 11
            try (InputStream input = exit.getTraceInputStream()) {
                if (input == null) {
                    return "";
                }

                String name = "trace-" + exit.getPid() + "-" + exit.getTimestamp() + ".bin";

                try (OutputStream output = new FileOutputStream(new File(directory, name))) {
                    byte[] buffer = new byte[64 * 1024];
                    int total = 0;
                    int count;

                    while (total < MAX_TRACE_BYTES && (count = input.read(buffer)) > 0) {
                        output.write(buffer, 0, count);
                        total += count;
                    }
                }

                return name;
            } catch (Throwable error) {
                Log.w(TAG, "Couldn't copy a trace", error);
                return "";
            }
        }
    }
}

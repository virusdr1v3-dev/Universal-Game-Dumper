package gd;

import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.util.concurrent.*;

/** Many files with one start of Java. The list holds "input TAB output" lines. Added for Game Dumper. */
public class Batch {
  public static void main(String[] a) throws Exception {
    int i = 0;
    for (String l : Files.readAllLines(Paths.get(a[0]), StandardCharsets.UTF_8)) {
      final String[] p = l.split("\t");
      final int n = i++;
      final String[] bad = new String[1];
      // Its own thread: some scripts nest deeply, and one that never ends must not stop the others.
      Thread t = new Thread(null, () -> { try { unluac.Main.decompile(p[0], p[1], new unluac.Configuration()); } catch (Throwable e) { bad[0] = String.valueOf(e.getMessage() == null ? e.getClass().getSimpleName() : e.getMessage()).replaceAll("[\\t\\r\\n]+", " "); } }, "lua", 256L << 20);
      t.setDaemon(true); t.start(); t.join(60000);
      if (t.isAlive()) bad[0] = "it took more than a minute";
      System.out.println(bad[0] == null ? "ok\t" + n : "bad\t" + n + "\t" + bad[0]);
    }
    System.exit(0);
  }
}

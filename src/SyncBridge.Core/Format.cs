namespace SyncBridge.Core;

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes} B" : $"{v:0.#} {units[u]}";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 1 ? "under a second"
        : t.TotalSeconds < 60 ? $"{t.TotalSeconds:0}s"
        : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes}m {t.Seconds}s"
        : $"{(int)t.TotalHours}h {t.Minutes}m";
}

using System.Xml;
using System.Xml.Linq;

namespace TrackerBuddy;

// File access that survives a busy tracker file and a full disk. UI thread only.
static class Files
{
    static readonly Dictionary<string, string> unsaved = new(); // path → text that could not be written yet

    // Why the last save failed, in words for the user; null once everything is on disk.
    public static string? SaveError { get; private set; }

    // Plain File.Read* / XDocument.Load ask Windows to keep writers out, so they fail while the tracker saves (and can block it).
    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // The tracker rewrites its file every minute: a locked or half-written file is normally fine a moment later.
    public static XElement ReadXml(string path, int tries = 4)
    {
        while (true)
        {
            try { using var s = Open(path); return XDocument.Load(s).Root!; }
            catch (Exception ex) when (--tries > 0 && IsBusy(ex)) { Thread.Sleep(50); }
        }
    }

    public static bool IsBusy(Exception ex) => ex is IOException or UnauthorizedAccessException or XmlException;

    public static string[] ReadLines(string path)
    {
        if (!unsaved.TryGetValue(path, out var text))
        {
            if (!File.Exists(path)) return [];
            using var r = new StreamReader(Open(path));
            text = r.ReadToEnd();
        }
        return text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    // Writes a temp file, then swaps it in: writing in place empties the old file first, so a full disk would lose it.
    // Never throws for a failed write; the text stays in memory (ReadLines sees it) and RetrySaves tries again.
    public static void Save(string path, string text)
    {
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
            unsaved.Remove(path);
            if (unsaved.Count == 0) SaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unsaved[path] = text;
            SaveError = Describe(ex);
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void RetrySaves()
    {
        foreach (var (path, text) in unsaved.ToList()) Save(path, text);
    }

    // ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL
    static string Describe(Exception ex) => (ex.HResult & 0xFFFF) is 39 or 112
        ? "Your disk is full. Free some space so Tracker Buddy can save its history and settings."
        : "Tracker Buddy can't save its history and settings: " + ex.Message;

    public static void SelfTest(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("TrackerBuddyTest").FullName;
        try
        {
            // The tracker has its file open for writing
            var xml = Path.Combine(dir, "p.xml");
            File.WriteAllText(xml, "<r><UserId>7</UserId></r>");
            using (new FileStream(xml, FileMode.Open, FileAccess.Write, FileShare.Read))
                check((int?)ReadXml(xml, 1).Element("UserId") == 7, "reads the tracker file while it is being written");

            // Fully locked: waits for the lock to go away, and gives up with a "busy" error if it does not
            var hold = new FileStream(xml, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Exception? busy = null;
            try { ReadXml(xml, 2); } catch (Exception ex) { busy = ex; }
            check(busy != null && IsBusy(busy), "a locked tracker file counts as busy");
            var release = Task.Run(() => { Thread.Sleep(60); hold.Dispose(); });
            check((int?)ReadXml(xml, 40).Element("UserId") == 7, "retries until the lock is gone");
            release.Wait();

            // Failed save (a folder sits where the temp file goes): old file intact, new text still served, then written
            var f = Path.Combine(dir, "logs.csv");
            Save(f, "old");
            check(SaveError == null && File.ReadAllText(f) == "old", "save");
            Directory.CreateDirectory(f + ".tmp");
            Save(f, "new\r\n");
            check(SaveError != null && File.ReadAllText(f) == "old", "failed save keeps the old file");
            check(ReadLines(f) is ["new"], "failed save is still readable");
            Directory.Delete(f + ".tmp");
            RetrySaves();
            check(SaveError == null && File.ReadAllText(f) == "new\r\n" && !File.Exists(f + ".tmp"), "save is retried");

            check(Describe(new IOException("x", unchecked((int)0x80070070))).StartsWith("Your disk is full"), "disk full message");
        }
        finally { Directory.Delete(dir, true); }
    }
}

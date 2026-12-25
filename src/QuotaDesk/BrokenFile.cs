using System.Globalization;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// A file of the person's that could not be understood always keeps a copy beside it before anything is
/// written over it, whatever the list or the settings. One place for all of them: each list had its own way, two in the same second
/// left the second without a copy (or over the first), and the Central's settings and the names given to conversations had none.
/// </summary>
internal static class BrokenFile
{
    /// <summary>A test's copy that fails (disk full, folder without permission).</summary>
    internal static bool FailForTests { get; set; }
    /// <summary>Called between two tries of a held file, in place of the wait.</summary>
    internal static Action? WaitForTests { get; set; }

    /// <summary>
    /// The copy's path; null when there is no file to keep. The same content is copied only once, so trying ten times does not leave
    /// ten copies. Throws when the copy could not be made: then nothing may be written over the file.
    /// </summary>
    internal static string? Keep(string path, string mark = ".ilegivel-", bool keepExtension = false)
    {
        byte[] bytes;
        try
        {
            using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var all = new MemoryStream();
            from.CopyTo(all);
            bytes = all.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        if (FailForTests) throw new IOException("cópia recusada pelo teste");
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var (name, tail) = keepExtension ? (Path.GetFileNameWithoutExtension(path) + mark, Path.GetExtension(path)) : (Path.GetFileName(path) + mark, "");
        foreach (var old in Directory.GetFiles(folder, name + "*" + tail)) if (Same(old, bytes)) return old;
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        // Whole under a name of its own first: half a copy never passes for one.
        var temp = Path.Combine(folder, "." + Guid.NewGuid().ToString("N")[..12] + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            for (var n = 1; ; n++)
            {
                var copy = Path.Combine(folder, name + stamp + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture)) + tail);
                try { File.Move(temp, copy, overwrite: false); return copy; }
                catch (IOException) when (File.Exists(copy)) { }   // another one in the same second: the next name
            }
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary><see cref="Keep"/> for a reading, which goes on without the copy; false = the copy is still owed, and the next save makes it first.</summary>
    internal static bool TryKeep(string path)
    {
        try { Keep(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The text of a file; null when there is none. A file held by another program for an instant is tried again: it is not a broken one.</summary>
    internal static string? Read(string path)
    {
        for (var attempt = 0; ; attempt++)
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (attempt < 3 && ex is IOException or UnauthorizedAccessException) { if (WaitForTests is { } wait) wait(); else Thread.Sleep(30); }
    }

    /// <summary>What the person reads when settings came back other than they were left.</summary>
    internal static string Said(string whose, string path, string instead, bool held) => held
        ? $"Outro programa estava com o arquivo de {whose} aberto, então {instead}. O arquivo não foi mexido e as mudanças feitas agora não ficam gravadas: feche o QuotaDesk e abra de novo."
        : $"O arquivo de {whose} estava com defeito, então {instead}. Uma cópia dele fica guardada na mesma pasta, com \"ilegivel\" no nome ({Path.GetFileName(path)}).";

    private static bool Same(string file, byte[] bytes)
    {
        try { return new FileInfo(file).Length == bytes.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

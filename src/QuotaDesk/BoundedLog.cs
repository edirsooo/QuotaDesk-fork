using System.Text;

namespace AIUsageMonitor;

internal static class BoundedLog
{
    private const int Limit = 512 * 1024;
    private static readonly object Gate = new();

    internal static void Append(string path, string line)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (line.Length > 16384) line = line[..16384];
            var entry = line + Environment.NewLine;
            var current = new FileInfo(path);
            if (current.Exists && current.Length + Encoding.UTF8.GetByteCount(entry) > Limit)
                File.Move(path, path + ".1", true);
            File.AppendAllText(path, entry, Encoding.UTF8);
        }
    }
}

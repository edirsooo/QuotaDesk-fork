using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AIUsageMonitor;

// Limpeza com revisão: the app itself finds leftovers of video work only inside folders the owner
// authorized, explains each one, and sends what he ticks to the Windows Recycle Bin (or, on a disk without one, to the
// review folder of that same disk). Nothing here deletes for good.

// ------------------------------------------------------------------ authorized folders, by volume identity

/// <summary>
/// An authorized folder, kept as the identity of its volume (the GUID Windows gives each volume) plus the path inside
/// it. A disk that comes back with another letter is found again; another disk sitting in the old letter is not taken
/// for it.
/// </summary>
internal sealed class CleanupPlace
{
    public string Volume { get; set; } = "";     // \\?\Volume{…}\
    public string Relative { get; set; } = "";   // path inside the volume, no leading backslash
    public string Label { get; set; } = "";      // volume label when it was linked
    public string Letter { get; set; } = "";     // last letter seen, e.g. "E:"
    public string Pc { get; set; } = "";         // computer where it was linked
    public DateTime Added { get; set; }
    [JsonIgnore] public string Key => Volume + "|" + Relative;
    [JsonIgnore] public string Name => Relative.Length == 0 ? Letter : Path.GetFileName(Relative.TrimEnd('\\'));
}

internal enum PlaceState { Ready, Disconnected, Missing, OtherPc }

/// <summary>An authorized folder as it is now: where it is (when it is reachable) and the chip text.</summary>
internal sealed record PlaceStatus(CleanupPlace Place, PlaceState State, string? Path, string Title)
{
    public bool Ready => State == PlaceState.Ready && Path is not null;
}

internal static class Volumes
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder name, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string fileName, StringBuilder volumePath, int size);

    /// <summary>"E:\" → "\\?\Volume{…}\" (null when Windows has no volume there: an empty card reader, a network drive).</summary>
    public static string? GuidOfRoot(string root)
    {
        var name = new StringBuilder(64);
        if (!root.EndsWith('\\')) root += "\\";
        return GetVolumeNameForVolumeMountPointW(root, name, name.Capacity) ? name.ToString() : null;
    }

    /// <summary>The mount point that holds a path ("E:\", or a folder a volume is mounted on).</summary>
    public static string? RootOf(string path)
    {
        var root = new StringBuilder(300);
        return GetVolumePathNameW(path, root, root.Capacity) ? root.ToString() : null;
    }

    public static string? GuidOf(string path) => RootOf(path) is { } root ? GuidOfRoot(root) : null;

    /// <summary>Volumes mounted on a drive letter now: GUID → "E:\".</summary>
    public static Dictionary<string, string> Mounted()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is DriveType.Network or DriveType.NoRootDirectory) continue;
                if (GuidOfRoot(drive.Name) is { } guid) map.TryAdd(guid, drive.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return map;
    }

    public static string Label(string root)
    {
        try { var d = new DriveInfo(root); return d.IsReady ? d.VolumeLabel : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    /// <summary>"{…}" out of "\\?\Volume{…}\" (the form the Recycle Bin settings use).</summary>
    public static string Braces(string volume)
    {
        var a = volume.IndexOf('{'); var b = volume.IndexOf('}');
        return a >= 0 && b > a ? volume[a..(b + 1)] : volume;
    }
}

internal static class CleanupPlaces
{
    public static string DefaultFile => Path.Combine(ClaudeIntegration.DataDirectory, "limpeza-pastas.json");
    public const string ReviewName = "QuotaDesk-Revisao";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static List<CleanupPlace> Load(string? file = null) => Load(file, out _);

    /// <summary><paramref name="unreadable"/>: the list exists but could not be read, so nothing may be written over it unasked.</summary>
    public static List<CleanupPlace> Load(string? file, out bool unreadable)
    {
        unreadable = false;
        try
        {
            var path = file ?? DefaultFile;
            if (BrokenFile.Read(path) is { } text) return JsonSerializer.Deserialize<List<CleanupPlace>>(text) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { unreadable = true; }
        return [];
    }

    /// <summary>Before a new list takes the place of one that could not be read: a copy of it stays beside.</summary>
    public static void KeepUnreadable(string? file = null) => BrokenFile.Keep(file ?? DefaultFile);

    public static void Save(IReadOnlyList<CleanupPlace> places, string? file = null)
    {
        var path = file ?? DefaultFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(places, Json));
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(temp, path);
    }

    private static string Norm(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd('\\') : full;
    }

    /// <summary>True when <paramref name="path"/> is the folder itself or something below it.</summary>
    public static bool IsInside(string path, string folder)
    {
        string p, f;
        try { p = Norm(path); f = Norm(folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (p.Equals(f, StringComparison.OrdinalIgnoreCase)) return true;
        return p.StartsWith(f.EndsWith('\\') ? f : f + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Why a folder cannot be authorized (null when it can). The review folders and the system stay out.</summary>
    public static string? FolderProblem(string? folder, string? reviewFolder = null)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Caminho vazio.";
        if (folder.StartsWith(@"\\", StringComparison.Ordinal)) return "Pastas de rede não são aceitas: só discos ligados a este computador.";
        string full;
        try { full = Norm(folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return "Caminho inválido."; }
        if (!Directory.Exists(full)) return "A pasta não existe.";
        var root = Path.GetPathRoot(full) ?? "";
        if (full.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "Escolha uma pasta, não o disco inteiro.";
        try
        {
            var type = new DriveInfo(root).DriveType;
            if (type is DriveType.Network or DriveType.CDRom or DriveType.NoRootDirectory) return "Esse tipo de disco não é aceito (rede ou CD).";
        }
        catch (ArgumentException) { return "Disco não reconhecido."; }
        foreach (var special in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            var sys = Environment.GetFolderPath(special);
            if (sys.Length > 0 && (IsInside(full, sys) || IsInside(sys, full))) return "Pasta do Windows ou de programas: não é aceita.";
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0 && IsInside(profile, full)) return "Essa pasta contém a pasta do usuário inteira. Escolha uma pasta mais específica.";
        if (full.Split('\\').Any(s => s.Equals(ReviewName, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(reviewFolder) && (IsInside(full, reviewFolder) || IsInside(reviewFolder, full))))
            return "É a pasta de revisão (ou está dentro dela): ela é esvaziada pela lixeira do título.";
        // A link anywhere on the way would make "inside this folder" mean another place.
        for (var d = new DirectoryInfo(full); d is not null && d.Parent is not null; d = d.Parent)
        {
            try { if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "A pasta (ou uma acima dela) é um atalho de pasta (link). Escolha a pasta de verdade."; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Não consegui ler a pasta."; }
        }
        if (Volumes.GuidOf(full) is null) return "Não consegui identificar este disco.";
        return null;
    }

    /// <summary>Links a folder: its volume identity, the path inside the volume, the label and letter to show.</summary>
    public static (CleanupPlace? Place, string? Problem) Create(string folder, IReadOnlyList<CleanupPlace> existing, string? reviewFolder = null)
    {
        if (FolderProblem(folder, reviewFolder) is { } problem) return (null, problem);
        var full = Norm(folder);
        var root = Volumes.RootOf(full) ?? Path.GetPathRoot(full)!;
        var guid = Volumes.GuidOfRoot(root)!;
        var place = new CleanupPlace
        {
            Volume = guid,
            Relative = full.Length > root.Length ? full[root.Length..].TrimStart('\\') : "",
            Label = Volumes.Label(root),
            Letter = root.TrimEnd('\\'),
            Pc = Environment.MachineName,
            Added = DateTime.Now,
        };
        foreach (var other in existing.Where(p => p.Volume.Equals(guid, StringComparison.OrdinalIgnoreCase)))
        {
            var a = "\\" + place.Relative + "\\"; var b = "\\" + other.Relative + "\\";
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return (null, "Essa pasta já está autorizada.");
            if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return (null, $"Já está dentro de uma pasta autorizada ({other.Name}).");
            if (b.StartsWith(a, StringComparison.OrdinalIgnoreCase)) return (null, $"Contém uma pasta já autorizada ({other.Name}). Remova a outra antes.");
        }
        return (place, null);
    }

    /// <summary>Where each authorized folder is now. Updates the letter (and label) of the ones found under a new letter.</summary>
    public static List<PlaceStatus> Resolve(IReadOnlyList<CleanupPlace> places, Dictionary<string, string>? mounted = null)
    {
        mounted ??= Volumes.Mounted();
        var list = new List<PlaceStatus>();
        foreach (var p in places)
        {
            var disk = p.Label.Length > 0 ? $"HD {p.Label}" : $"HD {p.Letter}";
            if (mounted.TryGetValue(p.Volume, out var root))
            {
                p.Letter = root.TrimEnd('\\');
                var label = Volumes.Label(root);
                if (label.Length > 0) p.Label = label;
                var path = Path.Combine(root, p.Relative);
                list.Add(Directory.Exists(path)
                    ? new PlaceStatus(p, PlaceState.Ready, path, $"{p.Letter} · {p.Name}")
                    : new PlaceStatus(p, PlaceState.Missing, null, $"{p.Letter} · {p.Name} · pasta não encontrada"));
            }
            else if (!p.Pc.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                list.Add(new PlaceStatus(p, PlaceState.OtherPc, null, $"{disk} · {p.Name} · vincular de novo"));
            else list.Add(new PlaceStatus(p, PlaceState.Disconnected, null, $"{disk} · desconectado"));
        }
        return list;
    }
}

// ------------------------------------------------------------------ what can be found

internal sealed record CleanupKind(string Key, int Order, string Group, string Chip, bool Checked, string Why);

internal static class CleanupKinds
{
    public static readonly CleanupKind Render = new("render", 0, "Segmentos de render", "segmentos de render", true,
        "Pedaços usados para montar o vídeo.");
    public static readonly CleanupKind Frames = new("frames", 1, "Sequências de quadros", "quadros temporários", true,
        "Imagens numeradas, uma por quadro.");
    public static readonly CleanupKind Premiere = new("premiere", 2, "Cache do Premiere", "cache do Premiere", true,
        "Arquivos de apoio do Premiere (áudio e ondas). Ele recria sozinho quando precisar.");
    public static readonly CleanupKind AfterEffects = new("aftereffects", 3, "Cache do After Effects", "cache do After Effects", true,
        "Cache do After Effects para tocar mais rápido. Ele recria sozinho.");
    public static readonly CleanupKind DaVinci = new("davinci", 4, "Cache do DaVinci", "cache do DaVinci", true,
        "Cache de render do DaVinci Resolve. Ele recria sozinho.");
    public static readonly CleanupKind WebTemp = new("webtemp", 5, "Temporários do Remotion e do Chrome", "temporário de render", true,
        "Sobras de um render do Remotion/Chrome. Cada render cria as suas de novo.");
    public static readonly CleanupKind Blend = new("blend", 6, "Cópias automáticas do Blender", "cópia do Blender", false,
        "Cópia automática do Blender; o arquivo .blend original continua.");
    public static readonly CleanupKind Autosave = new("autosave", 7, "Salvamentos automáticos", "salvamento automático", false,
        "Cópias automáticas do projeto, feitas de tempos em tempos; o projeto principal continua.");
    public static readonly CleanupKind Proxy = new("proxy", 8, "Proxies (versões leves dos vídeos)", "proxy", false,
        "Versão leve do vídeo, só para editar mais rápido; o vídeo original continua. Se faltar, o programa refaz (demora).");
    public static readonly CleanupKind Protected = new("protected", 20, "Protegidos (não entram)", "protegido", false, "");
    public static readonly CleanupKind Skipped = new("skipped", 21, "Pulados", "pulado", false, "");

    /// <summary>Folders whose whole content is of one kind. Exact names (case aside), or a known prefix.</summary>
    public static CleanupKind? OfFolder(string name)
    {
        if (name.StartsWith("_render_", StringComparison.OrdinalIgnoreCase)) return Render;
        if (Is(name, "Media Cache Files", "Media Cache", "Peak Files")) return Premiere;
        if (Is(name, "Disk Cache", "Adobe After Effects Disk Cache") || name.StartsWith("After Effects Disk Cache", StringComparison.OrdinalIgnoreCase)) return AfterEffects;
        if (Is(name, "CacheClip")) return DaVinci;
        if (Is(name, "Proxies", "Proxy", "ProxyMedia", "OptimizedMedia", "BL_proxy")) return Proxy;
        if (Is(name, "Adobe Premiere Pro Auto-Save", "Adobe After Effects Auto-Save")) return Autosave;
        // The names the tools give their own leftovers: "remotion-" alone also starts the name of a project.
        foreach (var prefix in new[] { "remotion-webpack-bundle-", "react-motion-render", "react-motion-graph", "puppeteer_dev_chrome_profile-", "puppeteer_dev_profile-" })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return WebTemp;
        return RemotionAssets.IsMatch(name) ? WebTemp : null;
    }

    private static readonly Regex RemotionAssets = new(@"^remotion-v\d[\w.-]*-assets", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What only a project has at its top: then it is not a leftover, whatever its name.</summary>
    public static bool LooksProject(string folder)
    {
        try
        {
            return File.Exists(Path.Combine(folder, "package.json")) || File.Exists(Path.Combine(folder, "tsconfig.json"))
                || Directory.Exists(Path.Combine(folder, "src")) || Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    // Names that say nothing about which video the frames belong to.
    private static readonly HashSet<string> PlainWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "frame", "frames", "quadro", "quadros", "img", "image", "images", "imagem", "imagens", "foto", "fotos", "photo", "photos", "dsc", "dscn",
        "print", "prints", "screenshot", "captura", "tela", "telas", "cena", "cenas", "scene", "shot", "take", "seq", "sequence", "sequencia", "sequência",
        "render", "renders", "out", "output", "png", "exr", "tif", "tiff", "temp", "tmp", "video", "videos", "vídeo", "vídeos", "clip", "slide", "slides",
        "anim", "teste", "test", "final", "entrega", "master", "sem", "com", "the",
    };
    private static readonly HashSet<string> FrameWords = new(StringComparer.OrdinalIgnoreCase)
        { "frame", "frames", "quadro", "quadros", "png", "exr", "tif", "tiff", "seq", "sequence", "sequencia", "sequência", "render" };
    private static readonly Regex Word = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);

    /// <summary>
    /// Does this video's name carry the name of the frames? "Vídeo v3_0001.png" and "Vídeo v3 final.mp4" do;
    /// "cena_001.png" and any other video do not. A date alone proved nothing: only this lets the frames come ticked.
    /// </summary>
    public static bool NamesRelate(string videoName, string framesName)
    {
        static List<string> Words(string text) => Word.Matches(text).Select(m => m.Value.ToLowerInvariant()).ToList();
        var frames = Words(framesName).Where(w => !FrameWords.Contains(w)).ToList();
        if (!frames.Any(w => w.Count(char.IsLetter) >= 3 && !PlainWords.Contains(w))) return false;
        var video = Words(System.IO.Path.GetFileNameWithoutExtension(videoName));
        for (var i = 0; i + frames.Count <= video.Count; i++)
            if (video.Skip(i).Take(frames.Count).SequenceEqual(frames)) return true;
        return false;
    }

    private static bool Is(string name, params string[] names) => names.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Project files of the editing programs: never offered (except inside an auto-save folder, unticked).</summary>
    public static readonly HashSet<string> ProjectExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".prproj", ".prel", ".plproj", ".drp", ".drt", ".dra", ".aep", ".aepx", ".aet", ".blend", ".psd", ".psb", ".ai", ".indd", ".idml",
        ".mogrt", ".c4d", ".ma", ".mb", ".max", ".kra", ".xcf", ".afphoto", ".afdesign", ".afpub", ".fig", ".sketch", ".xd", ".otio", ".fcpxml",
        ".aaf", ".omf", ".sesx", ".als", ".flp", ".ptx", ".rpp", ".nk", ".hip", ".spp", ".sbs", ".veg", ".kdenlive", ".mlt", ".edl",
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".mxf", ".mkv", ".webm", ".avi", ".m4v", ".gif" };

    public static bool IsProject(string path) => ProjectExtensions.Contains(Path.GetExtension(path));
    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));
    public static bool LooksFinal(string name) =>
        name.Contains("final", StringComparison.OrdinalIgnoreCase) || name.Contains("entrega", StringComparison.OrdinalIgnoreCase) || name.Contains("master", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A file of the review. Id: volume and file id read at the scan; without it the file is never sent.</summary>
internal sealed record CleanFile(string Path, long Bytes, DateTime WriteUtc, DiskCleanup.FileIdentity? Id = null);

/// <summary>One line of the review: a folder of a kind, a set of loose files of a kind in one folder, or one file.</summary>
internal sealed class CleanupItem
{
    public required CleanupKind Kind { get; set; }
    public required string Path { get; init; }        // the folder (groups, loose sets) or the file
    public bool IsFolder { get; init; }               // the whole folder belongs to the kind (may go too when it ends up empty)
    public string Shown { get; set; } = "";           // path shown, from the authorized folder's name down
    public string Count { get; set; } = "";           // "184 arquivos", "30 quadros"
    public List<CleanFile> Files { get; init; } = [];
    public long Bytes { get; set; }
    public DateTime NewestUtc { get; set; }
    public DateTime? LastAccessUtc { get; set; }
    public string Why { get; set; } = "";
    public bool Checked { get; set; }
    public bool Selectable { get; set; } = true;
    public string PlaceKey { get; init; } = "";
    public string Volume { get; init; } = "";

    public static CleanupItem Note(CleanupKind kind, string path, string why, string placeKey, string shown, long bytes = 0, DateTime? when = null) =>
        new() { Kind = kind, Path = path, Why = why, Selectable = false, PlaceKey = placeKey, Shown = shown, Bytes = bytes, NewestUtc = when ?? default };
}

/// <summary>
/// The scan of the authorized folders: runs on a worker, one folder tree at a time, never follows links, and hands
/// every item over as soon as it is complete (the window drains <see cref="Found"/> on a timer).
/// </summary>
internal sealed class CleanupScan
{
    public sealed record Root(string Path, string PlaceKey, string Volume, string Name);

    public readonly ConcurrentQueue<CleanupItem> Found = new();
    public int Files, Folders, Items, Notes;
    public volatile string Current = "";
    public volatile bool Done;
    public bool Cancelled;
    public string? Error;
    public long FirstItemMs = -1;
    public readonly Stopwatch Clock = new();
    /// <summary>"Now" of the age rules (tests move it).</summary>
    public DateTime NowUtc = DateTime.UtcNow;
    private const int MaxNotes = 5000;
    private readonly HashSet<string> _noted = new(StringComparer.OrdinalIgnoreCase);
    private Root _root = null!;
    private bool _accessReliable;

    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
        { "$RECYCLE.BIN", "System Volume Information", ".git", "node_modules", CleanupPlaces.ReviewName };
    private static readonly Regex FrameName = new(@"^(?<p>.*?)(?<n>\d{3,})\.(?<e>png|exr|tif|tiff)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BlendBackup = new(@"^(?<b>.+\.blend)\d{1,2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly EnumerationOptions Shallow = new() { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
    public const int MinFrames = 24;

    public void Run(IReadOnlyList<Root> roots, CancellationToken cancel)
    {
        DiskCleanup.EnterBusy();
        Clock.Start();
        try
        {
            foreach (var root in roots)
            {
                cancel.ThrowIfCancellationRequested();
                _root = root;
                _accessReliable = LastAccessReliable(root.Path);
                Walk(root.Path, cancel);
            }
        }
        catch (OperationCanceledException) { Cancelled = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error = ex.Message; }
        finally { Clock.Stop(); Done = true; DiskCleanup.ExitBusy(); }
    }

    private void Emit(CleanupItem item)
    {
        var work = item.Selectable;
        CleanupGate.Close(item);
        if (item.Selectable) Interlocked.Increment(ref Items);
        // Work the door closed is always shown with its size: it is not a note, so a note about its first file does not hide it.
        else if (!work)
        {
            if (Notes >= MaxNotes || !_noted.Add(item.Path)) return;
            Notes++;
        }
        if (FirstItemMs < 0) FirstItemMs = Clock.ElapsedMilliseconds;
        Found.Enqueue(item);
    }

    private string Shown(string path)
    {
        var rel = path.Length > _root.Path.Length ? path[_root.Path.Length..].TrimStart('\\') : "";
        return rel.Length == 0 ? _root.Name : _root.Name + "\\" + rel;
    }

    private void Note(CleanupKind kind, string path, string why, long bytes = 0, DateTime? when = null) =>
        Emit(CleanupItem.Note(kind, path, why, _root.PlaceKey, Shown(path), bytes, when));

    private static List<FileSystemInfo>? List(DirectoryInfo dir)
    {
        try { return dir.EnumerateFileSystemInfos("*", Shallow).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static bool IsSystem(FileAttributes a) => a.HasFlag(FileAttributes.System) && a.HasFlag(FileAttributes.Hidden);

    /// <summary>
    /// What a send cut half way left is never cleaned from there: the Bin would restore it to the
    /// intermediate folder, and its own place would be lost. It is only mentioned.
    /// </summary>
    private bool HeldBack(DirectoryInfo d)
    {
        if (!d.Name.StartsWith(CleanupSender.StagingPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        Note(CleanupKinds.Skipped, d.FullName, "guardado de um envio interrompido: fica para voltar ao lugar");
        return true;
    }

    /// <summary>Folder by folder with an explicit stack: deep trees cannot overflow and the cancel is checked often.</summary>
    private void Walk(string start, CancellationToken cancel)
    {
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(start));
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            Interlocked.Increment(ref Folders);
            Current = dir.FullName;
            var entries = List(dir);
            if (entries is null) { Note(CleanupKinds.Skipped, dir.FullName, "pasta que o Windows não deixou ler"); continue; }
            var files = new List<FileInfo>();
            foreach (var e in entries)
            {
                if (e is DirectoryInfo d)
                {
                    var a = d.Attributes;
                    if (a.HasFlag(FileAttributes.ReparsePoint)) { Note(CleanupKinds.Skipped, d.FullName, "atalho de pasta (link): não é seguido"); continue; }
                    if (IsSystem(a) || SkipFolders.Contains(d.Name) || HeldBack(d)) continue;
                    if (CleanupKinds.OfFolder(d.Name) is { } kind)
                    {
                        if (kind != CleanupKinds.WebTemp || !CleanupKinds.LooksProject(d.FullName)) { Group(d, kind, cancel); continue; }
                        Note(CleanupKinds.Protected, d.FullName, "parece projeto, não temporário · protegido");
                    }
                    stack.Push(d);
                }
                else if (e is FileInfo f) files.Add(f);
            }
            Interlocked.Add(ref Files, files.Count);
            Loose(dir, files, cancel);
        }
    }

    /// <summary>A folder whose whole content is of one kind (a cache, a render's segments, proxies…): one item.</summary>
    private void Group(DirectoryInfo top, CleanupKind kind, CancellationToken cancel)
    {
        var item = new CleanupItem { Kind = kind, Path = top.FullName, IsFolder = true, PlaceKey = _root.PlaceKey, Volume = _root.Volume, Shown = Shown(top.FullName) + "\\" };
        var stack = new Stack<DirectoryInfo>();
        stack.Push(top);
        int busy = 0; DateTime access = default;
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            Interlocked.Increment(ref Folders);
            Current = dir.FullName;
            var entries = List(dir);
            if (entries is null) { Note(CleanupKinds.Skipped, dir.FullName, "pasta que o Windows não deixou ler"); busy++; continue; }
            foreach (var e in entries)
            {
                if (e is DirectoryInfo d)
                {
                    if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Note(CleanupKinds.Skipped, d.FullName, "atalho de pasta (link): não é seguido"); continue; }
                    if (!IsSystem(d.Attributes) && !HeldBack(d)) stack.Push(d);
                    continue;
                }
                if (e is not FileInfo f) continue;
                Interlocked.Increment(ref Files);
                if (IsSystem(f.Attributes) || f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (kind != CleanupKinds.Autosave && CleanupKinds.IsProject(f.Name))
                { Note(CleanupKinds.Protected, f.FullName, "arquivo de projeto · protegido", f.Length, f.LastWriteTimeUtc); continue; }
                if (kind == CleanupKinds.Render && CleanupKinds.IsVideo(f.Name) && CleanupKinds.LooksFinal(f.Name))
                { Note(CleanupKinds.Protected, f.FullName, "parece a entrega final · protegido", f.Length, f.LastWriteTimeUtc); continue; }
                if (InUse(f.FullName, out var id) is { } held) { Note(CleanupKinds.Skipped, f.FullName, held, f.Length, f.LastWriteTimeUtc); busy++; continue; }
                Add(item, f, id);
                if (f.LastAccessTimeUtc > access) access = f.LastAccessTimeUtc;
            }
        }
        if (item.Files.Count == 0) return;
        item.Count = $"{item.Files.Count:N0} arquivo{(item.Files.Count == 1 ? "" : "s")}";
        var ok = kind.Checked;
        var why = kind.Why;
        if (kind == CleanupKinds.Render)
        {
            var final = FindFinal(top.Parent, item.NewestUtc);
            if (final is not null)
            {
                why += $" Há um vídeo mais novo ao lado: {final.Name}.";
                Note(CleanupKinds.Protected, final.FullName, "entrega final · protegido", final.Length, final.LastWriteTimeUtc);
            }
            else { why += " Não achei o vídeo final ao lado: confira antes."; ok = false; }
        }
        if (kind == CleanupKinds.WebTemp && NowUtc - item.NewestUtc < TimeSpan.FromDays(1)) ok = false;
        Finish(item, why, ok, busy, access);
    }

    private static void Add(CleanupItem item, FileInfo f, DiskCleanup.FileIdentity? id)
    {
        item.Files.Add(new CleanFile(f.FullName, f.Length, f.LastWriteTimeUtc, id));
        item.Bytes += f.Length;
        if (f.LastWriteTimeUtc > item.NewestUtc) item.NewestUtc = f.LastWriteTimeUtc;
    }

    /// <summary>Age, recent changes and files in use decide the default tick; the reason says so.</summary>
    private void Finish(CleanupItem item, string why, bool ok, int busy, DateTime access)
    {
        var days = (int)Math.Floor((NowUtc - item.NewestUtc).TotalDays);
        if (NowUtc - item.NewestUtc < TimeSpan.FromHours(24)) { why += " Mexido nas últimas 24 h: pode estar em uso, ficou desmarcado."; ok = false; }
        else why += $" Sem mexer há {days} dia{(days == 1 ? "" : "s")} (a idade é só um indício).";
        if (busy > 0) { why += $" {busy} arquivo{(busy == 1 ? "" : "s")} em uso ou sem leitura ficou de fora; o item ficou desmarcado."; ok = false; }
        item.Why = why;
        item.Checked = ok;
        if (_accessReliable && access > DateTime.MinValue.AddYears(1)) item.LastAccessUtc = access;
        Emit(item);
    }

    /// <summary>Loose files of one folder: Premiere cache files, Blender backups, numbered frame sequences.</summary>
    private void Loose(DirectoryInfo dir, List<FileInfo> files, CancellationToken cancel)
    {
        if (files.Count == 0) return;
        var names = new HashSet<string>(files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        CleanupItem? cache = null; int cacheBusy = 0; DateTime cacheAccess = default;
        var sequences = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (IsSystem(f.Attributes) || f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var ext = f.Extension.ToLowerInvariant();
            if (ext is ".cfa" or ".pek")
            {
                if (InUse(f.FullName, out var id) is { } why) { Note(CleanupKinds.Skipped, f.FullName, why, f.Length, f.LastWriteTimeUtc); cacheBusy++; continue; }
                cache ??= new CleanupItem { Kind = CleanupKinds.Premiere, Path = dir.FullName, PlaceKey = _root.PlaceKey, Volume = _root.Volume, Shown = Shown(dir.FullName) + "\\*.cfa, *.pek" };
                Add(cache, f, id);
                if (f.LastAccessTimeUtc > cacheAccess) cacheAccess = f.LastAccessTimeUtc;
                continue;
            }
            if (BlendBackup.Match(f.Name) is { Success: true } b)
            {
                var original = b.Groups["b"].Value;
                if (!names.Contains(original))
                { Note(CleanupKinds.Protected, f.FullName, $"o {original} não está ao lado: esta pode ser a única cópia · protegido", f.Length, f.LastWriteTimeUtc); continue; }
                if (InUse(f.FullName, out var id) is { } why) { Note(CleanupKinds.Skipped, f.FullName, why, f.Length, f.LastWriteTimeUtc); continue; }
                var item = new CleanupItem { Kind = CleanupKinds.Blend, Path = f.FullName, PlaceKey = _root.PlaceKey, Volume = _root.Volume, Shown = Shown(f.FullName) };
                Add(item, f, id);
                Finish(item, $"Cópia automática do Blender; o arquivo {original} original continua.", CleanupKinds.Blend.Checked, 0, f.LastAccessTimeUtc);
                continue;
            }
            if (FrameName.Match(f.Name) is { Success: true } m)
            {
                var key = m.Groups["p"].Value + "|" + m.Groups["e"].Value;
                if (!sequences.TryGetValue(key, out var list)) sequences[key] = list = [];
                list.Add(f);
            }
        }
        if (cache is not null)
        {
            cache.Count = $"{cache.Files.Count:N0} arquivo{(cache.Files.Count == 1 ? "" : "s")}";
            Finish(cache, CleanupKinds.Premiere.Why, true, cacheBusy, cacheAccess);
        }
        foreach (var (key, frames) in sequences)
        {
            if (frames.Count < MinFrames) continue;
            var ext = key[(key.IndexOf('|') + 1)..].ToUpperInvariant();
            var prefix = key[..key.IndexOf('|')];
            var item = new CleanupItem
            {
                Kind = CleanupKinds.Frames, Path = frames[0].FullName, PlaceKey = _root.PlaceKey, Volume = _root.Volume,
                Shown = Shown(dir.FullName) + "\\" + prefix + "####." + ext.ToLowerInvariant(),
            };
            int busy = 0; DateTime access = default;
            foreach (var f in frames)
            {
                cancel.ThrowIfCancellationRequested();
                if (InUse(f.FullName, out var id) is { } why) { Note(CleanupKinds.Skipped, f.FullName, why, f.Length, f.LastWriteTimeUtc); busy++; continue; }
                Add(item, f, id);
                if (f.LastAccessTimeUtc > access) access = f.LastAccessTimeUtc;
            }
            if (item.Files.Count == 0) continue;
            item.Count = $"{item.Files.Count:N0} quadros";
            // ticked only when the video carries the frames' name (or, when it is in the folder above, the name of
            // the frames' own folder). A newer video of something else says nothing about numbered images.
            var related = FindFinal(dir, item.NewestUtc, v => CleanupKinds.NamesRelate(v.Name, prefix) ||
                !string.Equals(v.DirectoryName, dir.FullName, StringComparison.OrdinalIgnoreCase) && CleanupKinds.NamesRelate(v.Name, dir.Name));
            var final = related ?? FindFinal(dir, item.NewestUtc);
            var text = $"{item.Files.Count:N0} quadros {ext} numerados.";
            var ok = true;
            if (related is null && final is not null)
            {
                text += $" Há um vídeo mais novo ao lado ({final.Name}), mas não dá para saber se veio deles.";
                ok = false;
            }
            else if (final is not null)
            {
                text += $" Há um vídeo mais novo com o mesmo nome: {final.Name}.";
                Note(CleanupKinds.Protected, final.FullName, "entrega final · protegido", final.Length, final.LastWriteTimeUtc);
            }
            else { text += " Não achei um vídeo feito depois deles: podem ser o render principal."; ok = false; }
            if (CleanupKinds.LooksFinal(prefix) || CleanupKinds.LooksFinal(dir.Name)) { text += " O nome parece de entrega: confira antes."; ok = false; }
            Finish(item, text, ok, busy, access);
        }
    }

    /// <summary>
    /// The delivery a render or frame sequence led to: a video in the folder or the one above, written after the
    /// pieces (2 minutes of slack). Its presence is the evidence that lets a render's pieces come ticked; frames also need the name.
    /// </summary>
    private static FileInfo? FindFinal(DirectoryInfo? start, DateTime newestPieceUtc, Func<FileInfo, bool>? accept = null)
    {
        FileInfo? best = null;
        var level = 0;
        for (var dir = start; dir is not null && level < 2; dir = dir.Parent, level++)
        {
            IEnumerable<FileInfo> videos;
            try { videos = dir.EnumerateFiles("*", Shallow).Where(f => CleanupKinds.IsVideo(f.Name)).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var v in videos)
            {
                if (v.Length <= 0 || v.Name.Contains("proxy", StringComparison.OrdinalIgnoreCase)) continue;
                if (v.LastWriteTimeUtc < newestPieceUtc - TimeSpan.FromMinutes(2)) continue;
                if (accept is not null && !accept(v)) continue;
                if (best is null || v.LastWriteTimeUtc > best.LastWriteTimeUtc) best = v;
            }
            if (best is not null) return best;
        }
        return best;
    }

    /// <summary>Opened with no sharing: fails while any program (a render, the editor) holds the file.</summary>
    public static string? InUse(string path) => InUse(path, out _);

    /// <summary>Same check, and the file's identity (volume + file id) read through that same handle.</summary>
    public static string? InUse(string path, out DiskCleanup.FileIdentity? id)
    {
        id = null;
        try { using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None); id = DiskCleanup.ReadId(handle); return null; }
        catch (UnauthorizedAccessException) { return "sem permissão para abrir"; }
        catch (FileNotFoundException) { return "sumiu durante a leitura"; }
        catch (DirectoryNotFoundException) { return "sumiu durante a leitura"; }
        catch (IOException) { return "em uso por outro programa"; }
    }

    /// <summary>The last-access date is only a hint, and only shown when NTFS keeps it (Windows may switch that off).</summary>
    public static bool LastAccessReliable(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path)!;
            if (!string.Equals(new DriveInfo(root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) return false;
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            var value = key?.GetValue("NtfsDisableLastAccessUpdate");
            var n = value is int i ? unchecked((uint)i) : 0x80000000u;
            return (n & 1) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return false; }
    }
}

// ------------------------------------------------------------------ sending: Recycle Bin, or the disk's review folder

internal enum SendOutcome { Recycled, Moved, Skipped, Failed }

internal sealed record SendLine(string Path, long Bytes, SendOutcome Outcome, string Why, CleanupItem Item)
{
    /// <summary>Left the folder, but the Shell did not confirm it reached the Recycle Bin: not "stayed where it was".</summary>
    public bool Unconfirmed => Outcome == SendOutcome.Skipped && Why == CleanupSender.UnconfirmedWhy;
}

internal sealed class SendReport
{
    public readonly List<SendLine> Lines = [];
    public int Recycled, Moved, Skipped, Failed, Unconfirmed;
    public long RecycledBytes, MovedBytes;
    public readonly SortedSet<string> ReviewFolders = new(StringComparer.OrdinalIgnoreCase);
    public bool Stopped;

    public void Add(SendLine line)
    {
        lock (Lines)
        {
            Lines.Add(line);
            switch (line.Outcome)
            {
                case SendOutcome.Recycled: Recycled++; RecycledBytes += line.Bytes; if (line.Why.Length > 0) Unconfirmed++; break;
                case SendOutcome.Moved: Moved++; MovedBytes += line.Bytes; break;
                case SendOutcome.Skipped: Skipped++; if (line.Unconfirmed) Unconfirmed++; break;
                default: Failed++; break;
            }
        }
    }
}

/// <summary>Where the selection of one disk goes, decided (and shown) before anything moves.</summary>
internal sealed record VolumePlan(string Volume, string Root, string Label, bool Recycle, string? Why, string? Warning, long Bytes, int Files, int Items, string ReviewFolder);

internal static class CleanupSender
{
    /// <summary>Tests: treat every disk as one without Recycle Bin, and put the review folder somewhere else.</summary>
    internal static bool ForceReviewForTests;
    internal static string? ReviewRootForTests;
    /// <summary>Tests: simulate missing ACL support, override journal path, or force journal failure.</summary>
    internal static bool ForceNoAclsForTests;
    internal static string? JournalPathForTests;
    internal static bool FailJournalForTests;
    /// <summary>Tests: called right after staging succeeds (before RecycleOnce) to test rollback collisions.</summary>
    internal static Action<string, string>? AfterStageForTests;
    /// <summary>Tests: called with each file right before the Shell takes it, before "Parar" is looked at.</summary>
    internal static Action<string>? PreDeleteForTests;
    /// <summary>Tests: called with each file after the Shell's pre-item checks passed, before it is authorized.</summary>
    internal static Action<string>? AfterCheckForTests;

    internal static string JournalPath => JournalPathForTests ?? Path.Combine(ClaudeIntegration.DataDirectory, "limpeza-registro.jsonl");
    /// <summary>Size at which the journal turns into its older half (".1"); a check lowers it.</summary>
    internal static long JournalMax = 2 * 1024 * 1024;
    private static readonly object JournalSync = new();

    /// <summary>Appends one persistent JSONL record of a stage, recycle, putback or review move.</summary>
    internal static bool WriteJournal(string opId, string phase, string origin, string target, DiskCleanup.FileIdentity? id, long bytes, string? detail = null)
    {
        if (FailJournalForTests) return false;
        try
        {
            var path = JournalPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var line = JsonSerializer.Serialize(new
            {
                opId, ts = DateTimeOffset.Now.ToString("O"), phase, origin, target,
                volume = id?.Volume, idLow = id?.IdLow, idHigh = id?.IdHigh, bytes, detail
            });
            lock (JournalSync)
            {
                if (_journalKeepers > 0) AppendKeptLocked(path, line + Environment.NewLine);
                else
                {
                    if (File.Exists(path) && new FileInfo(path).Length > JournalMax) TurnJournal(path);
                    JournalOpens++;
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // a send writes two or three lines per file, and each one opened the journal, asked its size and closed
    // it again (tens of thousands of times in a big cleaning). While a send or a "Devolver ao lugar" runs, the file now
    // stays open: every line still goes to Windows before the file it speaks of is touched (unbuffered write and Flush,
    // what closing the file gave), so a line is never lost that the old way would have kept. Shared for reading only, as
    // each write already was. Outside a send nothing is held and a line is written as it always was.
    private static FileStream? _journal;   // these three only under JournalSync
    private static string? _journalAt;
    private static int _journalKeepers;
    /// <summary>Checks only: how many times the journal's file was opened to write.</summary>
    internal static int JournalOpens;

    /// <summary>Until disposed, the journal stays open between its lines. Sends at the same time share it.</summary>
    internal static IDisposable KeepJournalOpen()
    {
        lock (JournalSync) _journalKeepers++;
        return new JournalKeeper();
    }

    private sealed class JournalKeeper : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (JournalSync) if (--_journalKeepers == 0) CloseJournalLocked();
        }
    }

    private static void CloseJournalLocked()
    {
        var open = _journal;
        (_journal, _journalAt) = (null, null);
        try { open?.Dispose(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // every line was already handed over
    }

    private static void AppendKeptLocked(string path, string text)
    {
        try
        {
            if (_journal is not null && !string.Equals(_journalAt, path, StringComparison.OrdinalIgnoreCase)) CloseJournalLocked();   // a check moved it
            if (_journal is { } open ? open.Length > JournalMax : File.Exists(path) && new FileInfo(path).Length > JournalMax)
            {
                CloseJournalLocked();   // it is about to be renamed
                TurnJournal(path);
            }
            if (_journal is null)
            {
                JournalOpens++;
                // The same opening File.AppendAllText does; bufferSize 1 = no buffer of ours, each Write goes straight to Windows.
                _journal = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1);
                _journalAt = path;
            }
            var bytes = new UTF8Encoding(false).GetBytes(text);
            _journal.Write(bytes, 0, bytes.Length);
            _journal.Flush();
        }
        catch
        {
            CloseJournalLocked();   // the next line starts over, as each line did before
            throw;
        }
    }

    /// <summary>
    /// The journal takes the place of its older half. What that half still holds open (a file out of its
    /// place) is copied into it first: the journal is the only thing that knows where the file came from. Cut at any
    /// point, at worst a line is there twice; with a half that cannot be read now, nothing is replaced.
    /// </summary>
    private static void TurnJournal(string path)
    {
        List<string> older = [], newer = [];
        if (!ReadJournal(path + ".1", older) || !ReadJournal(path, newer)) return;
        var here = newer.ToHashSet(StringComparer.Ordinal);
        var open = OpenEntries(older.Concat(newer)).Values.Select(e => e.Line).Where(l => !here.Contains(l)).ToList();
        if (open.Count > 0) File.AppendAllText(path, Environment.NewLine + string.Join(Environment.NewLine, open) + Environment.NewLine, new UTF8Encoding(false));
        File.Move(path, path + ".1", overwrite: true);
    }

    internal const string UnconfirmedWhy = "saiu da pasta, mas o Windows não confirmou que está na Lixeira (confira a Lixeira)";

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct RecycleInfo { public uint Size; public long Bytes; public long Items; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBinW(string? root, ref RecycleInfo info);

    /// <summary>Does this disk have a usable Recycle Bin (and protected staging support), and how much can it hold?</summary>
    public static (bool Ok, long Capacity, long Used, string? Why) RecycleSupport(string root, string volume)
    {
        if (ForceReviewForTests) return (false, 0, 0, "teste: disco sem Lixeira");
        try
        {
            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Removable) return (false, 0, 0, "pendrive ou cartão");
            if (drive.DriveType is not DriveType.Fixed) return (false, 0, 0, "esse tipo de disco não tem Lixeira do Windows");
            // Protected staging needs persistent ACLs on the volume; without them, offer review folder before confirmation.
            if (ForceNoAclsForTests || !DiskCleanup.SupportsPersistentAcls(root))
                return (false, 0, 0, "este disco não suporta pasta intermediária protegida para a Lixeira");
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var policy = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
                if (policy?.GetValue("NoRecycleFiles") is int n && n == 1) return (false, 0, 0, "a Lixeira do Windows está desligada neste computador");
            }
            long capacity = drive.TotalSize / 20;   // without a saved setting, assume 5% of the disk (Windows' default is at least that)
            using (var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{Volumes.Braces(volume)}"))
            {
                if (key?.GetValue("NukeOnDelete") is int nuke && nuke == 1) return (false, 0, 0, "a Lixeira está desligada neste disco");
                if (key?.GetValue("MaxCapacity") is int mb && mb > 0) capacity = mb * 1048576L;
            }
            var info = new RecycleInfo { Size = (uint)Marshal.SizeOf<RecycleInfo>() };
            if (SHQueryRecycleBinW(root, ref info) != 0) return (false, 0, 0, "o Windows não confirmou a Lixeira deste disco");
            return (true, capacity, info.Bytes, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        { return (false, 0, 0, "não consegui ler o disco"); }
    }

    public static string ReviewFolderFor(string root, DateTime day) =>
        Path.Combine(ReviewRootForTests ?? (string.Equals(root, Path.GetPathRoot(DiskCleanup.DefaultFolder), StringComparison.OrdinalIgnoreCase) ? DiskCleanup.DefaultFolder : Path.Combine(root, CleanupPlaces.ReviewName)), day.ToString("yyyy-MM-dd"));

    /// <summary>One plan per disk of the selection: Recycle Bin when it can hold the batch, the disk's review folder otherwise.</summary>
    internal const string RequestedReview = "revisão solicitada";
    internal static List<VolumePlan> ReviewPlan(IEnumerable<CleanupItem> chosen, DateTime day, Dictionary<string, string>? mounted, string? folder = null)
    {
        return chosen.GroupBy(i => i.Volume, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var review = folder ?? ReviewRootForTests ?? DiskCleanup.DefaultFolder;
            var drive = Path.GetPathRoot(review) ?? "";
            var ready = drive.Length > 0 && mounted != null && mounted.TryGetValue(group.Key, out var root) &&
                string.Equals(root, drive, StringComparison.OrdinalIgnoreCase);
            return new VolumePlan(group.Key, ready ? drive : "", "", false, RequestedReview, null,
                group.Sum(i => i.Bytes), group.Sum(i => i.Files.Count), group.Count(),
                ready ? Path.Combine(review, day.ToString("yyyy-MM-dd")) : "");
        }).ToList();
    }

    public static List<VolumePlan> Plan(IEnumerable<CleanupItem> items, DateTime day, Dictionary<string, string>? mounted = null)
    {
        mounted ??= Volumes.Mounted();
        var plans = new List<VolumePlan>();
        foreach (var group in items.Where(i => i.Selectable && i.Checked).GroupBy(i => i.Volume, StringComparer.OrdinalIgnoreCase))
        {
            var bytes = group.Sum(i => i.Bytes);
            var files = group.Sum(i => i.Files.Count);
            if (!mounted.TryGetValue(group.Key, out var root))
            {
                plans.Add(new VolumePlan(group.Key, "", "", false, "disco desconectado", null, bytes, files, group.Count(), ""));
                continue;
            }
            var label = Volumes.Label(root);
            var (ok, capacity, used, why) = RecycleSupport(root, group.Key);
            string? warning = null;
            if (ok && bytes > capacity)
            {
                ok = false;
                why = $"a Lixeira deste disco guarda até {DiskCleanup.Size(capacity)} e a seleção passa disso (o Windows apagaria de vez)";
            }
            else if (ok && bytes > capacity - used)
                warning = "a Lixeira deste disco vai encher: o Windows apaga de vez os itens mais antigos que já estavam nela";
            plans.Add(new VolumePlan(group.Key, root, label, ok, why, warning, bytes, files, group.Count(), ReviewFolderFor(root, day)));
        }
        return plans;
    }

    private static Task _current = Task.CompletedTask;

    /// <summary>A send, or a return of files left half way, is running now; it only ends after the last file was put back.</summary>
    internal static bool Busy => !_current.IsCompleted;

    /// <summary>Ends when the send in course really ends, its put-back included, whatever its result.</summary>
    internal static Task Idle() => Task.WhenAny(_current);

    /// <summary>
    /// Closing the app: waits, with no limit, for the send or the return in course. After it, the window gets
    /// only a moment to take the result, so a mark left behind in it can never hold the app.
    /// </summary>
    internal static async Task EndedAsync(Func<bool> windowWorking, int moment = 3000)
    {
        for (var late = 0; Busy || windowWorking() && late < moment;)
        {
            if (Busy) { await Idle(); late = 0; }
            else late += 60;
            await Task.Delay(60);
        }
    }

    /// <summary>Waits, up to a limit, for the send in course to end.</summary>
    internal static bool WaitCurrent(int milliseconds)
    {
        try { return _current.Wait(milliseconds); }
        catch (AggregateException) { return true; }   // ended with an error: it is over all the same
    }

    /// <summary>Runs <see cref="Send"/> on its own STA thread (the Shell's file operation needs one).</summary>
    public static Task<SendReport> SendAsync(IReadOnlyList<CleanupItem> items, IReadOnlyList<PlaceStatus> places, IReadOnlyList<VolumePlan> plans,
        Action<int, int>? progress, CancellationToken cancel, IntPtr owner)
    {
        var done = new TaskCompletionSource<SendReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(Send(items, places, plans, progress, cancel, owner)); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "QuotaDesk limpeza" };
        thread.SetApartmentState(ApartmentState.STA);
        _current = done.Task;
        thread.Start();
        return done.Task;
    }

    /// <summary>
    /// Item by item, file by file: each file is checked again right before it goes (still inside the authorized
    /// folder on the same disk, no link on the way, same size and date as in the review, not in use). Then it goes to
    /// the Recycle Bin through the Shell — which says, per file, whether it really landed there — or is moved to the
    /// disk's review folder. Never a permanent delete.
    /// </summary>
    public static SendReport Send(IReadOnlyList<CleanupItem> items, IReadOnlyList<PlaceStatus> places, IReadOnlyList<VolumePlan> plans,
        Action<int, int>? progress, CancellationToken cancel, IntPtr owner)
    {
        DiskCleanup.EnterBusy();
        var report = new SendReport();
        var journal = KeepJournalOpen();   // one opening for the whole send, closed with it whatever happens
        try
        {
            // Asked again here, whatever the window sent.
            var chosen = items.Where(i => i.Selectable && i.Checked && CleanupGate.Leaves(i.Kind)).ToList();
            var total = chosen.Sum(i => i.Files.Count);
            var done = 0;
            var placeOf = places.Where(p => p.Ready).ToDictionary(p => p.Place.Key, p => p.Path!, StringComparer.OrdinalIgnoreCase);
            var planOf = plans.ToDictionary(p => p.Volume, StringComparer.OrdinalIgnoreCase);
            var pending = new List<(CleanFile File, CleanupItem Item)>();
            var folders = new List<CleanupItem>();
            void Flush()
            {
                if (pending.Count == 0) return;
                // "Parar" before the batch is handed to the Shell keeps it where it is.
                if (cancel.IsCancellationRequested) { report.Stopped = true; return; }
                // Each file is checked again right before the batch goes, not only when it joined it.
                var ready = new List<(CleanFile File, CleanupItem Item)>();
                foreach (var entry in pending)
                {
                    var why = placeOf.TryGetValue(entry.Item.PlaceKey, out var path) ? Verify(entry.File, entry.Item, path) : "a pasta autorizada não está disponível agora (disco desconectado?)";
                    if (why is null) ready.Add(entry);
                    else report.Add(new SendLine(entry.File.Path, entry.File.Bytes, SendOutcome.Skipped, why, entry.Item));
                }
                if (ready.Count > 0) RecycleBatch(ready, report, owner, cancel, placeOf);
                done += pending.Count;
                pending.Clear();
                progress?.Invoke(done, total);
            }
            foreach (var item in chosen)
            {
                if (cancel.IsCancellationRequested) { report.Stopped = true; break; }
                planOf.TryGetValue(item.Volume, out var plan);
                string? itemProblem = !placeOf.TryGetValue(item.PlaceKey, out var placePath) ? "a pasta autorizada não está disponível agora (disco desconectado?)"
                    : plan is null || plan.Root.Length == 0 ? "disco desconectado" : null;
                var moved = new List<CleanFile>();
                foreach (var file in item.Files)
                {
                    if (cancel.IsCancellationRequested) { report.Stopped = true; break; }
                    var why = itemProblem ?? Verify(file, item, placePath!);
                    if (why is not null) { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, why, item)); done++; continue; }
                    if (plan!.Recycle)
                    {
                        pending.Add((file, item));
                        if (pending.Count >= 250) Flush();
                        if (report.Stopped) break;
                    }
                    else
                    {
                        var line = MoveToReview(file, item, plan, placePath!, cancel);
                        report.Add(line);
                        if (line.Why == StoppedWhy) { report.Stopped = true; done++; break; }
                        if (line.Outcome == SendOutcome.Moved) { moved.Add(file); report.ReviewFolders.Add(plan.ReviewFolder); }
                        done++;
                        if (done % 50 == 0) progress?.Invoke(done, total);
                    }
                }
                if (moved.Count > 0) WriteReviewNote(item, moved, plan!);
                if (item.IsFolder && plan is { Recycle: true } && itemProblem is null) folders.Add(item);
                if (report.Stopped) break;
            }
            if (!report.Stopped) Flush();
            // "Parar": what was still waiting to go to the Bin stays where it is, and no folder is touched.
            if (report.Stopped)
            {
                foreach (var (file, item) in pending) report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "parado antes de enviar", item));
                done += pending.Count; pending.Clear();
                // The files never reached are listed as pending too, so the report accounts for every chosen file.
                HashSet<string> seen;
                lock (report.Lines) seen = new(report.Lines.Select(l => l.Path), StringComparer.OrdinalIgnoreCase);
                foreach (var item in chosen)
                    foreach (var file in item.Files)
                        if (seen.Add(file.Path)) report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, StoppedWhy, item));
            }
            else
            {
                // A folder of a kind (a cache, a render's pieces) whose files all went: the empty folder follows them.
                foreach (var item in folders)
                {
                    if (cancel.IsCancellationRequested) { report.Stopped = true; break; }   // between folders too
                    // "Parar" heard while a folder was being looked at, even the last one, reaches the report.
                    if (!placeOf.TryGetValue(item.PlaceKey, out var stopAt)) continue;
                    if (RecycleEmptyFolder(item, stopAt, cancel)) { report.Stopped = true; break; }
                }
            }
            progress?.Invoke(total, total);
        }
        finally { journal.Dispose(); DiskCleanup.ExitBusy(); }
        return report;
    }

    private static string? Verify(CleanFile file, CleanupItem item, string placePath)
    {
        string full;
        try { full = Path.GetFullPath(file.Path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return "caminho inválido"; }
        if (!CleanupPlaces.IsInside(full, placePath) || full.Length <= placePath.TrimEnd('\\').Length) return "fora das pastas autorizadas";
        if (item.Kind != CleanupKinds.Autosave && CleanupKinds.IsProject(full)) return "arquivo de projeto: protegido";
        var root = Path.GetPathRoot(full) ?? "";
        // Asked again for every file, no cache: a disk swapped in the middle of the send is noticed.
        var guid = Volumes.GuidOfRoot(root);
        if (guid is null || !guid.Equals(item.Volume, StringComparison.OrdinalIgnoreCase)) return "o disco mudou desde a varredura";
        // No link between the authorized folder and the file (a folder may have been swapped for a link since); each
        // folder on the way is opened through its own handle, never followed.
        switch (DiskCleanup.FoldersAbove(placePath, full))
        {
            case DiskCleanup.Above.Link: return "está dentro de um atalho de pasta (link)";
            case DiskCleanup.Above.Missing or DiskCleanup.Above.Changed: return "a pasta não existe mais";
        }
        var info = new FileInfo(full);
        try
        {
            if (!info.Exists) return "não existe mais";
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || (info.Attributes.HasFlag(FileAttributes.System) && info.Attributes.HasFlag(FileAttributes.Hidden))) return "arquivo de sistema ou atalho";
            if (info.Length != file.Bytes || info.LastWriteTimeUtc != file.WriteUtc) return "mudou depois da varredura";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "não consegui ler o arquivo"; }
        if (CleanupScan.InUse(full, out var now) is { } held) return held;
        // The same file as in the scan: volume and file id. Without a recorded identity it is never sent.
        if (file.Id is not { } want) return NoIdWhy;
        return now == want ? null : SwappedWhy;
    }

    private const string StoppedWhy = "parado antes de enviar";
    internal const string NoIdWhy = "não deu para confirmar que é o mesmo arquivo da varredura";
    internal const string SwappedWhy = "mudou depois da varredura (outro arquivo no mesmo lugar)";

    private static SendLine MoveToReview(CleanFile file, CleanupItem item, VolumePlan plan, string placePath, CancellationToken cancel)
    {
        // "Parar" during the check (it can wait on a file in use) keeps this file where it is.
        if (cancel.IsCancellationRequested) return new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, StoppedWhy, item);
        if (file.Id is not { } id) return new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, NoIdWhy, item);
        try
        {
            var root = Path.GetPathRoot(file.Path)!;
            var baseTarget = Path.Combine(plan.ReviewFolder, file.Path[root.Length..]);
            var folder = Path.GetDirectoryName(baseTarget)!;
            // The review folder must be a real folder on this disk: no link on its way, before it is
            // created and again, through a held handle, right before the move.
            if (DiskCleanup.LinkOnTheWay(folder)) return new SendLine(file.Path, file.Bytes, SendOutcome.Failed, TargetLinkWhy, item);
            Directory.CreateDirectory(folder);
            var targetDirId = DiskCleanup.ReadId(folder);
            if (targetDirId is null) return new SendLine(file.Path, file.Bytes, SendOutcome.Failed, "não deu para confirmar a pasta de revisão", item);
            var stem = Path.Combine(folder, Path.GetFileNameWithoutExtension(baseTarget));
            var opId = Guid.NewGuid().ToString("N")[..10];
            var target = baseTarget;
            for (var n = 2; File.Exists(target) || Directory.Exists(target); n++) target = $"{stem} ({n}){Path.GetExtension(file.Path)}";
            for (var attempt = 0; attempt < 16; attempt++)
            {
                // Record origin, target and identity before moving; keep file untouched if journal fails.
                if (!WriteJournal(opId, "review-pending", file.Path, target, id, file.Bytes))
                    return new SendLine(file.Path, file.Bytes, SendOutcome.Failed, "não deu para gravar o registro antes de mover; arquivo mantido no lugar", item);
                var (result, error) = DiskCleanup.MoveByHandle(file.Path, placePath, id, file.Bytes, file.WriteUtc, target, () => cancel.IsCancellationRequested, targetDirId);
                if (result == DiskCleanup.HandleMove.Exists)
                {
                    WriteJournal(opId, "review-collision", file.Path, target, id, file.Bytes);
                    target = $"{stem} ({attempt + 2}-{Guid.NewGuid().ToString("N")[..4]}){Path.GetExtension(file.Path)}";
                    continue;
                }
                if (result == DiskCleanup.HandleMove.Moved)
                {
                    WriteJournal(opId, "review-ok", file.Path, target, id, file.Bytes);
                    return new SendLine(file.Path, file.Bytes, SendOutcome.Moved, "", item);
                }
                WriteJournal(opId, "review-failed", file.Path, target, id, file.Bytes, $"{result}:{error}");
                return result switch
                {
                    DiskCleanup.HandleMove.Stopped => new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, StoppedWhy, item),
                    DiskCleanup.HandleMove.Changed => new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, SwappedWhy, item),
                    DiskCleanup.HandleMove.Gone => new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "não existe mais", item),
                    DiskCleanup.HandleMove.Link => new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "está dentro de um atalho de pasta (link)", item),
                    DiskCleanup.HandleMove.TargetLink => new SendLine(file.Path, file.Bytes, SendOutcome.Failed, TargetLinkWhy, item),
                    _ => new SendLine(file.Path, file.Bytes, SendOutcome.Failed, "não deu para mover: " + (error != 0 ? new System.ComponentModel.Win32Exception(error).Message : "o Windows recusou"), item),
                };
            }
            return new SendLine(file.Path, file.Bytes, SendOutcome.Failed, "colisão repetida na pasta de revisão", item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new SendLine(file.Path, file.Bytes, SendOutcome.Failed, "não deu para mover: " + ex.Message, item); }
    }

    private const string TargetLinkWhy = "a pasta de revisão passa por um atalho de pasta (link): não movido";

    /// <summary>One line per item in "LEIA-ME.txt" of the day's review folder (the default folder).</summary>
    private static void WriteReviewNote(CleanupItem item, List<CleanFile> moved, VolumePlan plan)
    {
        try
        {
            Directory.CreateDirectory(plan.ReviewFolder);
            var root = Path.GetPathRoot(item.Path)!;
            var rel = item.Path.Length > root.Length ? item.Path[root.Length..] : item.Path;
            var size = DiskCleanup.Size(moved.Sum(f => f.Bytes));
            var count = moved.Count == 1 ? "1 arquivo" : $"{moved.Count} arquivos";
            File.AppendAllText(Path.Combine(plan.ReviewFolder, "LEIA-ME.txt"),
                $"{rel}{(item.IsFolder ? "\\" : "")} — {item.Kind.Chip}: {item.Why} ({count}, {size}) · movido pela Limpeza do QuotaDesk às {DateTime.Now:HH:mm}{Environment.NewLine}",
                new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- the Shell's file operation (IFileOperation): recycle, with a per-file answer

    private const uint FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMMKDIR = 0x200, FOF_NOERRORUI = 0x400,
        FOF_WANTNUKEWARNING = 0x4000, FOFX_RECYCLEONDELETE = 0x80000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IntPtr item);

    /// <summary>
    /// A file on its way to the Recycle Bin: moved, through the handle that checked it, into a protected
    /// folder of its own next to it (<see cref="At"/>); the Shell recycles it from there. The report keeps the original path.
    /// </summary>
    private sealed record Staged(CleanFile File, CleanupItem Item, string At, string Stop, DiskCleanup.FileIdentity Id, DiskCleanup.FileIdentity StagingDirId, string OpId);

    /// <summary>Name of the intermediate folder made next to the files of a batch (a short random part keeps it new).</summary>
    internal const string StagingPrefix = "_QuotaDesk-lixeira-";
    private const string StagingWhy = "não deu para preparar o envio à Lixeira";

    /// <summary>
    /// Sends a batch to the Recycle Bin and checks, file by file, that it left the disk and landed in the Bin. Each file
    /// is first moved through the very handle that checked it (identity, size, date, no link above it) into a new
    /// protected intermediate folder on the same disk, with origin, destination and identity persisted in
    /// the journal before moving: the Shell, which works by path, then only ever sees a protected folder the app just
    /// created. What does not reach the Bin goes back to its original place (or stays recoverable on collision).
    /// </summary>
    private static void RecycleBatch(List<(CleanFile File, CleanupItem Item)> batch, SendReport report, IntPtr owner, CancellationToken cancel,
        IReadOnlyDictionary<string, string> placeOf)
    {
        var made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // intermediate folder -> authorized folder
        try
        {
            var remaining = Stage(batch, report, cancel, placeOf, made);
            while (remaining.Count > 0)
            {
                var left = RecycleOnce(remaining, report, owner, cancel);
                if (left.Count == 0) return;
                if (left.Count >= remaining.Count)
                {
                    foreach (var s in left) report.Add(PutBack(s, SendOutcome.Failed, "o Windows parou o lote antes deste arquivo"));
                    return;
                }
                remaining = left;
            }
        }
        finally
        {
            // The intermediate folders go once empty (through a handle, never recursively); one still holding a file stays.
            foreach (var (folder, stop) in made)
            {
                try { DiskCleanup.RemoveEmptyFolder(folder, stop); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
    }

    /// <summary>
    /// Moves each file of the batch by its validated handle into a protected folder next to it, recording origin,
    /// destination and identity in the journal before and after each move. "Parar" during this step
    /// puts back what was already moved; a file that cannot be logged or moved stays where it is.
    /// </summary>
    private static List<Staged> Stage(List<(CleanFile File, CleanupItem Item)> batch, SendReport report, CancellationToken cancel,
        IReadOnlyDictionary<string, string> placeOf, Dictionary<string, string> made)
    {
        var staged = new List<Staged>();
        var folderOf = new Dictionary<string, (string Path, DiskCleanup.FileIdentity Id)>(StringComparer.OrdinalIgnoreCase);   // original folder -> its protected intermediate folder
        var opId = Guid.NewGuid().ToString("N")[..10];
        var stopped = false;
        foreach (var (file, item) in batch)
        {
            stopped |= cancel.IsCancellationRequested;
            if (stopped) { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, StoppedWhy, item)); continue; }
            if (file.Id is not { } id) { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, NoIdWhy, item)); continue; }
            if (!placeOf.TryGetValue(item.PlaceKey, out var stop))
            { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "a pasta autorizada não está disponível agora (disco desconectado?)", item)); continue; }
            string full, parent;
            try { full = Path.GetFullPath(file.Path); parent = Path.GetDirectoryName(full) ?? ""; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "caminho inválido", item)); continue; }
            if (parent.Length == 0) { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "caminho inválido", item)); continue; }
            if (!folderOf.TryGetValue(parent, out var folder))
            {
                var fresh = NewStagingFolder(parent);
                if (fresh is null) { report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Failed, StagingWhy + ": não consegui criar a pasta intermediária protegida", item)); continue; }
                folderOf[parent] = folder = fresh.Value;
                made[fresh.Value.Path] = stop;
            }
            var target = Path.Combine(folder.Path, Path.GetFileName(full));
            // Persist origin, destination and identity before moving; never move if journal cannot be written.
            if (!WriteJournal(opId, "stage-pending", full, target, id, file.Bytes))
            {
                report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Failed, StagingWhy + ": não consegui gravar o registro de recuperação", item));
                continue;
            }
            var (result, error) = DiskCleanup.MoveByHandle(full, stop, id, file.Bytes, file.WriteUtc, target, () => cancel.IsCancellationRequested, expectedTargetDirId: folder.Id);
            switch (result)
            {
                case DiskCleanup.HandleMove.Moved:
                    WriteJournal(opId, "stage-ok", full, target, id, file.Bytes);
                    staged.Add(new Staged(file, item, target, stop, id, folder.Id, opId));
                    AfterStageForTests?.Invoke(full, target);
                    break;
                case DiskCleanup.HandleMove.Stopped:
                    WriteJournal(opId, "stage-stopped", full, target, id, file.Bytes);
                    stopped = true;
                    report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, StoppedWhy, item));
                    break;
                case DiskCleanup.HandleMove.Changed:
                    WriteJournal(opId, "stage-changed", full, target, id, file.Bytes);
                    report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, SwappedWhy, item));
                    break;
                case DiskCleanup.HandleMove.Gone:
                    WriteJournal(opId, "stage-gone", full, target, id, file.Bytes);
                    report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "não existe mais", item));
                    break;
                case DiskCleanup.HandleMove.Link:
                    WriteJournal(opId, "stage-link", full, target, id, file.Bytes);
                    report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, "está dentro de um atalho de pasta (link)", item));
                    break;
                default:
                    WriteJournal(opId, "stage-failed", full, target, id, file.Bytes, $"{result}:{error}");
                    report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Failed,
                        StagingWhy + (error != 0 ? ": " + new System.ComponentModel.Win32Exception(error).Message : ""), item));
                    break;
            }
        }
        if (stopped)
        {
            report.Stopped = true;
            foreach (var s in staged) report.Add(PutBack(s, SendOutcome.Skipped, StoppedWhy));
            staged.Clear();
        }
        return staged;
    }

    /// <summary>A new staging folder with a Protected DACL (no inherited permissions), verified on the same volume.</summary>
    internal static (string Path, DiskCleanup.FileIdentity Id)? NewStagingFolder(string parent) =>
        DiskCleanup.CreateProtectedDirectory(parent, StagingPrefix);

    /// <summary>
    /// A file that did not reach the Bin goes back to its original place, again through a handle that checks it is
    /// the same file, even after cancellation. Origin, destination and identity are journaled before and
    /// after; on collision at the original path the new file is untouched and the recoverable staged path is preserved.
    /// </summary>
    private static SendLine PutBack(Staged s, SendOutcome outcome, string why)
    {
        WriteJournal(s.OpId, "putback-pending", s.At, s.File.Path, s.Id, s.File.Bytes, why);
        var (result, error) = DiskCleanup.MoveByHandle(s.At, s.Stop, s.Id, s.File.Bytes, s.File.WriteUtc, s.File.Path, () => false);
        if (result == DiskCleanup.HandleMove.Moved)
        {
            WriteJournal(s.OpId, "putback-ok", s.At, s.File.Path, s.Id, s.File.Bytes, why);
            return new SendLine(s.File.Path, s.File.Bytes, outcome, why, s.Item);
        }
        if (result == DiskCleanup.HandleMove.Exists)
        {
            WriteJournal(s.OpId, "putback-collision", s.At, s.File.Path, s.Id, s.File.Bytes, $"recoverable:{s.At}");
            return new SendLine(s.File.Path, s.File.Bytes, SendOutcome.Failed, $"{why}; já existe outro arquivo na origem — mantido recuperável em {s.At}", s.Item);
        }
        WriteJournal(s.OpId, "putback-failed", s.At, s.File.Path, s.Id, s.File.Bytes, $"{result}:{error};recoverable:{s.At}");
        return new SendLine(s.File.Path, s.File.Bytes, SendOutcome.Failed, $"{why}; não voltou ao lugar e ficou recuperável em {s.At}", s.Item);
    }

    // ---- files a send that ended half way left in an intermediate folder

    /// <summary>A file still in its "_QuotaDesk-lixeira-*" folder: where it was, where it is and what it must still be.</summary>
    internal sealed record Stranded(string OpId, string Origin, string At, DiskCleanup.FileIdentity Id, long Bytes);

    /// <summary>
    /// What the journal (and its older half, ".1") says was taken out of its place and neither reached the Bin nor came
    /// back, and that can come back now: the same file is still there and its place is free. Only reads; a broken line is
    /// skipped. Nothing while a send runs.
    /// </summary>
    internal static List<Stranded> FindStranded()
    {
        if (Busy) return [];
        var lines = new List<string>();
        lock (JournalSync) foreach (var path in new[] { JournalPath + ".1", JournalPath }) ReadJournal(path, lines);
        return OpenEntries(lines).Values.Select(e => e.File).Where(CanComeBack).ToList();
    }

    /// <summary>What the lines say left its place and neither reached the Bin nor came back, with the line that says so.</summary>
    private static Dictionary<string, (Stranded File, string Line)> OpenEntries(IEnumerable<string> lines)
    {
        var open = new Dictionary<string, (Stranded File, string Line)>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                var e = json.RootElement;
                string? Text(string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                if (Text("opId") is not { } op || Text("origin") is not { Length: > 0 } origin || Text("target") is not { Length: > 0 } target) continue;
                switch (Text("phase"))
                {
                    case "stage-pending" or "stage-ok":
                        if (e.GetProperty("volume").TryGetUInt64(out var volume) && e.GetProperty("idLow").TryGetUInt64(out var low)
                            && e.GetProperty("idHigh").TryGetUInt64(out var high) && e.GetProperty("bytes").TryGetInt64(out var bytes))
                            open[target] = (new Stranded(op, origin, target, new DiskCleanup.FileIdentity(volume, low, high), bytes), line);
                        break;
                    case "recycled": open.Remove(target); break;
                    case "stage-stopped" or "stage-changed" or "stage-gone" or "stage-link": open.Remove(target); break;   // it never left
                    case "putback-ok": open.Remove(origin); break;   // there the origin is the intermediate folder
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
        }
        return open;
    }

    /// <summary>False when the file is there and could not be read to the end.</summary>
    private static bool ReadJournal(string path, List<string> lines)
    {
        try
        {
            if (!File.Exists(path)) return true;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line) if (line.Length > 0) lines.Add(line);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The path in the journal is never trusted: an intermediate folder of the app, right beside the place the file left,
    /// on the same disk, with no link on either way, holding the very file that was recorded, and the place still free.
    /// </summary>
    private static bool CanComeBack(Stranded s)
    {
        try
        {
            if (!Path.IsPathFullyQualified(s.At) || !Path.IsPathFullyQualified(s.Origin)) return false;
            string at = Path.GetFullPath(s.At), origin = Path.GetFullPath(s.Origin);
            if (Path.GetDirectoryName(at) is not { } folder || Path.GetDirectoryName(folder) is not { } beside || Path.GetDirectoryName(origin) is not { } home) return false;
            if (!Path.GetFileName(folder).StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(at).Equals(Path.GetFileName(origin), StringComparison.OrdinalIgnoreCase)) return false;
            if (!File.Exists(at) || File.Exists(origin) || Directory.Exists(origin)) return false;
            if (DiskCleanup.LinkOnTheWay(folder) || DiskCleanup.LinkOnTheWay(home)) return false;
            if (DiskCleanup.CanonicalPath(beside) is not { } a || DiskCleanup.CanonicalPath(home) is not { } b || !a.Equals(b, StringComparison.OrdinalIgnoreCase)) return false;
            return DiskCleanup.ReadId(home)?.Volume == s.Id.Volume && DiskCleanup.ReadId(at) == s.Id && new FileInfo(at).Length == s.Bytes
                && !File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>"Devolver ao lugar": each file goes back through the handle that checks it. Never over another file, and nothing is deleted.</summary>
    internal static Task<(int Back, int Kept)> PutBackAsync(IReadOnlyList<Stranded> files)
    {
        var task = Task.Run(() =>
        {
            DiskCleanup.EnterBusy();
            var journal = KeepJournalOpen();
            try
            {
                var back = files.Count(PutBack);
                return (back, files.Count - back);
            }
            finally { journal.Dispose(); DiskCleanup.ExitBusy(); }
        });
        _current = task;
        return task;
    }

    private static bool PutBack(Stranded s)
    {
        if (!CanComeBack(s) || !WriteJournal(s.OpId, "putback-pending", s.At, s.Origin, s.Id, s.Bytes, "devolver ao lugar")) return false;
        try
        {
            var stop = Path.GetDirectoryName(Path.GetDirectoryName(s.At)!)!;
            var (result, error) = DiskCleanup.MoveByHandle(s.At, stop, s.Id, s.Bytes, File.GetLastWriteTimeUtc(s.At), s.Origin, () => false);
            WriteJournal(s.OpId, result switch { DiskCleanup.HandleMove.Moved => "putback-ok", DiskCleanup.HandleMove.Exists => "putback-collision", _ => "putback-failed" },
                s.At, s.Origin, s.Id, s.Bytes, result == DiskCleanup.HandleMove.Moved ? "devolver ao lugar" : $"{result}:{error};recoverable:{s.At}");
            return result == DiskCleanup.HandleMove.Moved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>
    /// Recycles a single conversation file for <see cref="CentralLibrary"/> on an STA thread using the same protected
    /// staging folder and validated handle path.
    /// </summary>
    internal static bool RecycleSingleForLibrary(string file, string[] roots, DiskCleanup.FileIdentity? expectedId, out string? stagedPath, out string? error)
    {
        string? staged = null, err = null;
        var ok = false;
        var thread = new Thread(() =>
        {
            try
            {
                var full = Path.GetFullPath(file);
                var parent = Path.GetDirectoryName(full) ?? "";
                if (parent.Length == 0 || !File.Exists(full)) { err = "arquivo não encontrado"; return; }
                var info = new FileInfo(full);
                var id = expectedId ?? DiskCleanup.ReadId(full);
                if (id is null) { err = "identidade não confirmada"; return; }
                var stop = roots.FirstOrDefault(r => DiskCleanup.FoldersAbove(r, full) == DiskCleanup.Above.Clear) ?? parent;
                var fresh = NewStagingFolder(parent);
                if (fresh is null) { err = "pasta intermediária protegida indisponível"; return; }
                var target = Path.Combine(fresh.Value.Path, Path.GetFileName(full));
                staged = target;
                try
                {
                    var (mv, mvErr) = DiskCleanup.MoveByHandle(full, stop, id.Value, info.Length, info.LastWriteTimeUtc, target, () => false, fresh.Value.Id);
                    if (mv != DiskCleanup.HandleMove.Moved) { err = $"movimento falhou ({mv}:{mvErr})"; return; }
                    var dummyItem = new CleanupItem { Kind = CleanupKinds.Premiere, Path = full, PlaceKey = stop, Volume = "" };
                    var entry = new Staged(new CleanFile(full, info.Length, info.LastWriteTimeUtc, id), dummyItem, target, stop, id.Value, fresh.Value.Id, Guid.NewGuid().ToString("N")[..10]);
                    var rep = new SendReport();
                    var left = RecycleOnce([entry], rep, IntPtr.Zero, CancellationToken.None);
                    if (left.Count > 0) { PutBack(entry, SendOutcome.Failed, "interrompido"); err = "o Windows não completou o envio"; return; }
                    if (rep.Recycled == 1) { ok = true; return; }
                    err = rep.Lines.FirstOrDefault()?.Why ?? "não confirmado na Lixeira";
                }
                finally
                {
                    try { DiskCleanup.RemoveEmptyFolder(fresh.Value.Path, stop); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException) { err = ex.Message; }
        }) { IsBackground = true, Name = "QuotaDesk lixeira conversa" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        stagedPath = staged;
        error = err;
        return ok;
    }

    /// <summary>One run of the Shell's file operation. Checks SetOperationFlags, Advise and FinishOperations before accepting success.</summary>
    private static List<Staged> RecycleOnce(List<Staged> batch, SendReport report, IntPtr owner, CancellationToken cancel)
    {
        var sink = new ProgressSink { Cancel = cancel };
        foreach (var s in batch) sink.Expected[s.At] = (s.Id, s.Stop);
        var queued = new List<Staged>();
        IFileOperation? op = null;
        var stopped = false;
        uint cookie = 0;
        var advised = false;
        try
        {
            op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            // The nuke warning stays on: if Windows would ever destroy instead of recycling, it asks instead of doing it.
            // Check HRESULT of SetOperationFlags and Advise before queuing or performing operations.
            var hrFlags = op.SetOperationFlags(FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOF_NOERRORUI | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE);
            if (hrFlags < 0)
            {
                sink.Error = $"SetOperationFlags recusado (0x{hrFlags:X8})";
                queued.AddRange(batch);
            }
            else
            {
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                var hrAdvise = op.Advise(sink, out cookie);
                if (hrAdvise < 0)
                {
                    sink.Error = $"Advise recusado (0x{hrAdvise:X8})";
                    queued.AddRange(batch);
                }
                else
                {
                    advised = true;
                    foreach (var entry in batch)
                    {
                        var id = ShellItemId;
                        if (SHCreateItemFromParsingName(entry.At, IntPtr.Zero, ref id, out var ptr) != 0 || ptr == IntPtr.Zero)
                        { report.Add(PutBack(entry, SendOutcome.Failed, "o Windows não achou o arquivo")); continue; }
                        try { if (op.DeleteItem(ptr, IntPtr.Zero) == 0) queued.Add(entry); else report.Add(PutBack(entry, SendOutcome.Failed, "o Windows recusou o envio")); }
                        finally { Marshal.Release(ptr); }
                    }
                    // Last look at "Parar" right before the Shell starts: nothing queued has moved yet.
                    stopped = cancel.IsCancellationRequested;
                    if (queued.Count > 0 && !stopped)
                    {
                        var hrPerform = op.PerformOperations();
                        if (hrPerform < 0 && !sink.Aborted && sink.Refused.Count == 0 && sink.Error is null)
                            sink.Error = $"PerformOperations (0x{hrPerform:X8})";
                    }
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            foreach (var entry in batch.Where(b => !queued.Contains(b) && !report.Lines.Any(l => l.Path == b.File.Path)))
                queued.Add(entry);
            sink.Error = ex.Message;
        }
        finally
        {
            if (op is not null)
            {
                if (advised) { try { op.Unadvise(cookie); } catch (COMException) { } }
                Marshal.ReleaseComObject(op);
            }
        }
        var left = new List<Staged>();
        if (stopped)
        {
            report.Stopped = true;
            foreach (var s in queued) report.Add(PutBack(s, SendOutcome.Skipped, StoppedWhy));
            return left;
        }
        if (sink.Aborted) report.Stopped = true;
        // FinishOperations must have run with success (or expected abort/refusal after already-authorized items).
        var batchFinishedOk = sink.Finished && (sink.FinishHr >= 0 || sink.Aborted || sink.Refused.Count > 0);
        foreach (var s in queued)
        {
            var (file, item) = (s.File, s.Item);
            var gone = !File.Exists(s.At);
            var started = sink.Results.TryGetValue(s.At, out var result);
            if (gone && result.Recycled && batchFinishedOk)
            {
                WriteJournal(s.OpId, "recycled", file.Path, s.At, s.Id, file.Bytes, "Restaurar na Lixeira devolve ao caminho target");
                report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Recycled, "", item));
            }
            // Refused by the check right before the Shell took it: another file, or a link above it.
            else if (!gone && sink.Refused.TryGetValue(s.At, out var refusal)) report.Add(PutBack(s, SendOutcome.Skipped, refusal));
            // Stopped inside the batch: the files the Shell had not started yet are pending, not failures.
            else if (!gone && sink.Aborted && (!started || result.Hr is 0 or unchecked((int)0x800704C7) or ProgressSink.UserCancelled))
                report.Add(PutBack(s, SendOutcome.Skipped, StoppedWhy));
            // The Shell dropped the rest of the run after a refused file: handed over again.
            else if (!gone && !started && sink.Refused.Count > 0 && sink.Error is null) left.Add(s);
            else if (gone)
            {
                WriteJournal(s.OpId, "recycle-unconfirmed", file.Path, s.At, s.Id, file.Bytes, $"finished={sink.Finished};finishHr=0x{sink.FinishHr:X8};hr=0x{result.Hr:X8}");
                report.Add(new SendLine(file.Path, file.Bytes, SendOutcome.Skipped, CleanupSender.UnconfirmedWhy, item));
            }
            else report.Add(PutBack(s, SendOutcome.Failed,
                sink.Error is { } e ? "erro do Windows: " + e : result.Hr != 0 ? $"o Windows não enviou (código 0x{result.Hr:X8})" : "o Windows não enviou"));
        }
        return left;
    }

    /// <summary>
    /// The folder of a kind, once it holds no file at all, is removed folder by folder, deepest first, each only while
    /// empty: nothing is ever removed recursively, so a file that arrives meanwhile keeps its folder.
    /// Each removal goes through a handle with no link up to the authorized folder. Returns true when
    /// "Parar" stopped it, checked again right before each folder is removed, the last one included.
    /// </summary>
    private static bool RecycleEmptyFolder(CleanupItem item, string stopAt, CancellationToken cancel)
    {
        try
        {
            var dir = new DirectoryInfo(item.Path);
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            // Walked one level at a time and stopped at the first link, before going into it: a recursive
            // enumeration went through links before they were filtered out.
            var oneLevel = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 };
            var subs = new List<DirectoryInfo>();
            var stack = new Stack<DirectoryInfo>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                if (cancel.IsCancellationRequested) return true;
                foreach (var sub in stack.Pop().EnumerateDirectories("*", oneLevel))
                {
                    if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
                    subs.Add(sub);
                    stack.Push(sub);
                }
            }
            foreach (var sub in subs.OrderByDescending(d => d.FullName.Count(c => c == '\\')).Append(dir))
            {
                if (cancel.IsCancellationRequested) return true;
                try
                {
                    if (sub.EnumerateFileSystemInfos().Any()) return false;
                    // Last look at "Parar" after the listing, immediately before the removal.
                    if (cancel.IsCancellationRequested) return true;
                    // And once more inside the removal, after its own checks, right before the folder goes.
                    if (!DiskCleanup.RemoveEmptyFolder(sub.FullName, stopAt, () => cancel.IsCancellationRequested)) return cancel.IsCancellationRequested;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    internal static string? PathOf(IntPtr shellItem)
    {
        if (shellItem == IntPtr.Zero) return null;
        var item = (IShellItem)Marshal.GetObjectForIUnknown(shellItem);
        try
        {
            if (item.GetDisplayName(SIGDN_FILESYSPATH, out var name) != 0 || name == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(name); } finally { Marshal.FreeCoTaskMem(name); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(IntPtr owner);
        [PreserveSig] int ApplyPropertiesToItem(IntPtr item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int MoveItem(IntPtr item, IntPtr destination, IntPtr newName, IntPtr sink);
        [PreserveSig] int MoveItems(IntPtr items, IntPtr destination);
        [PreserveSig] int CopyItem(IntPtr item, IntPtr destination, IntPtr copyName, IntPtr sink);
        [PreserveSig] int CopyItems(IntPtr items, IntPtr destination);
        [PreserveSig] int DeleteItem(IntPtr item, IntPtr sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IntPtr destination, uint attributes, IntPtr name, IntPtr templateName, IntPtr sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid riid, out IntPtr result);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint form, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IntPtr other, uint hint, out int order);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr newName);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int hr, IntPtr created);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr created);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr created);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created);
        [PreserveSig] int PreNewItem(uint flags, IntPtr destination, IntPtr newName);
        [PreserveSig] int PostNewItem(uint flags, IntPtr destination, IntPtr newName, IntPtr templateName, uint attributes, int hr, IntPtr item);
        [PreserveSig] int UpdateProgress(uint total, uint soFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    /// <summary>Hears, per file, the Shell's result and whether a copy now exists in the Recycle Bin.</summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    internal sealed class ProgressSink : IFileOperationProgressSink
    {
        public readonly Dictionary<string, (int Hr, bool Recycled)> Results = new(StringComparer.OrdinalIgnoreCase);
        public string? Error;
        public bool Finished;
        public int FinishHr;
        public int StartOperations() => 0;
        public int FinishOperations(int result) { Finished = true; FinishHr = result; return 0; }
        public int PreRenameItem(uint flags, IntPtr item, IntPtr newName) => 0;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int hr, IntPtr created) => 0;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName) => 0;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr created) => 0;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName) => 0;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr created) => 0;
        /// <summary>"Parar" is looked at before each file of a batch: the Shell stops, the rest stays where it is.</summary>
        public CancellationToken Cancel;
        public bool Aborted;
        /// <summary>What each queued file must still be right before the Shell takes it: identity and the authorized folder above it.</summary>
        public readonly Dictionary<string, (DiskCleanup.FileIdentity Id, string Stop)> Expected = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Files refused by that last check, with the reason shown in the report.</summary>
        public readonly Dictionary<string, string> Refused = new(StringComparer.OrdinalIgnoreCase);
        internal const int UserCancelled = unchecked((int)0x80270000);   // COPYENGINE_E_USER_CANCELLED
        private const int Abort = unchecked((int)0x80004004);            // E_ABORT

        /// <summary>
        /// Right before the Shell takes each file: "Parar" first (the Shell stops and nothing after it
        /// moves), then the file must still be the scanned one with no link above it. A failure code here makes the
        /// Shell drop this file and the rest of the run.
        /// </summary>
        public int PreDeleteItem(uint flags, IntPtr item)
        {
            string? path = null;
            try { path = PathOf(item) is { } p ? Path.GetFullPath(p) : null; }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException or NotSupportedException or PathTooLongException) { }
            if (path is not null) CleanupSender.PreDeleteForTests?.Invoke(path);
            if (Cancel.IsCancellationRequested) { Aborted = true; return UserCancelled; }
            if (path is null || !Expected.TryGetValue(path, out var want)) { if (path is not null) Refused[path] = NoIdWhy; return Abort; }
            string? why = DiskCleanup.FoldersAbove(want.Stop, path) switch
            {
                DiskCleanup.Above.Clear => null,
                DiskCleanup.Above.Link => "está dentro de um atalho de pasta (link)",
                _ => "a pasta não existe mais",
            };
            why ??= DiskCleanup.ReadId(path) == want.Id ? null : SwappedWhy;
            if (why is not null) { Refused[path] = why; return Abort; }
            CleanupSender.AfterCheckForTests?.Invoke(path);
            // "Parar" heard while the checks above ran (they open every folder on the way): looked at again right
            // before this file is authorized.
            if (Cancel.IsCancellationRequested) { Aborted = true; return UserCancelled; }
            return 0;
        }
        public int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created)
        {
            try
            {
                if (PathOf(item) is { } path) Results[Path.GetFullPath(path)] = (hr, hr >= 0 && created != IntPtr.Zero);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException) { }
            return 0;
        }
        public int PreNewItem(uint flags, IntPtr destination, IntPtr newName) => 0;
        public int PostNewItem(uint flags, IntPtr destination, IntPtr newName, IntPtr templateName, uint attributes, int hr, IntPtr item) => 0;
        public int UpdateProgress(uint total, uint soFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}

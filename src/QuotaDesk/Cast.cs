using System.Reflection;

namespace AIUsageMonitor;

/// <summary>
/// Which characters sit in the rooms.
/// - "personal": extra characters (present only in the local personal build).
/// - "female": voxel chibi female cast (embedded as alt-voxel-*.png; default in Community/Pro).
/// - "male": voxel chibi male cast (embedded as male-voxel-*.png; selectable in all editions).
/// </summary>
internal static class Cast
{
    public const string Personal = "personal";
    public const string Female = "female";
    public const string Male = "male";

    /// <summary>The desk sprites of the voxel chibi casts have a wider canvas (hair/head): this much on each side.</summary>
    private const int ChibiPadX = 20;

    private static readonly Lazy<string[]> EmbeddedNames = new(() => Assembly.GetExecutingAssembly().GetManifestResourceNames());
    private static readonly Lazy<bool> HasPersonal = new(() => EmbeddedNames.Value.Any(n => n.EndsWith(".voxel-claude-type-a.png", StringComparison.OrdinalIgnoreCase)));
    private static readonly Lazy<bool> HasFemale = new(() => EmbeddedNames.Value.Any(n => n.Contains(".alt-voxel-", StringComparison.OrdinalIgnoreCase)));
    private static readonly Lazy<bool> HasMale = new(() => EmbeddedNames.Value.Any(n => n.Contains(".male-voxel-", StringComparison.OrdinalIgnoreCase)));

    private static readonly Lazy<IReadOnlyList<string>> AvailableList = new(() =>
    {
        var list = new List<string>();
#if !PRO && !COMMUNITY && !SALE
        if (HasPersonal.Value) list.Add(Personal);
#endif
        if (HasFemale.Value) list.Add(Female);
        if (HasMale.Value) list.Add(Male);
        if (list.Count == 0) list.Add(Female);
        return list;
    });

    public static IReadOnlyList<string> Available => AvailableList.Value;
    public static bool CanSwitch => Available.Count > 1;

    private static string _current = LoadInitial();

    private static string LoadInitial()
    {
        var s = AppSettings.Load();
        if (s.CastId is { Length: > 0 } id && Available.Contains(id)) return id;
        if (s.AltCast && Available.Contains(Female)) return Female;
        return Available[0];
    }

    /// <summary>Active cast identifier ("personal", "female" or "male").</summary>
    public static string Current => Available.Contains(_current) ? _current : Available[0];

    /// <summary>Backwards-compatible flag: true when showing one of the chibi casts (female/male).</summary>
    public static bool Chosen => Current != Personal;

    /// <summary>True when a chibi cast is showing (wider desk canvas).</summary>
    public static bool Alt => Current != Personal;

    /// <summary>Changes with every switch: caches of scaled sprites compare it and start over.</summary>
    public static int Version { get; private set; }

    public static int PadX => Alt ? ChibiPadX : 0;

    public static event Action? Changed;

    public static string Label(string id) => id switch
    {
        Personal => "Pessoal",
        Female => "Feminino",
        Male => "Masculino",
        _ => id,
    };

    public static string NextLabel()
    {
        var list = Available;
        if (list.Count < 2) return Label(Current);
        var idx = list.ToList().IndexOf(Current);
        return Label(list[(idx + 1) % list.Count]);
    }

    public static void Set(string id)
    {
        if (!Available.Contains(id)) return;
        if (_current == id) return;
        _current = id;
        Version++;
        CreativeVoxelOffice.Release();
        OrgVoxelOffice.Release();
        PcTech.Release();
        Changed?.Invoke();
    }

    /// <summary>Backwards-compatible overload (false = personal/first, true = female).</summary>
    public static void Set(bool alt) => Set(alt ? Female : (Available.Contains(Personal) ? Personal : Available[0]));

    public static void Toggle()
    {
        var list = Available;
        if (list.Count < 2) return;
        var idx = list.ToList().IndexOf(Current);
        Set(list[(idx + 1) % list.Count]);
    }

    /// <summary>
    /// Opens an embedded picture. When built with SEALED_ART, embedded sprites are stored scrambled and unscrambled
    /// here on read. Open-source Community builds read plain PNG streams directly.
    /// </summary>
    public static Stream Open(Assembly assembly, string resource)
    {
        var stream = assembly.GetManifestResourceStream(resource)!;
#if SEALED_ART
        using (stream)
        {
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            var state = 0x9E3779B9u ^ (uint)data.Length;
            for (var i = 0; i < data.Length; i++)
            {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                data[i] ^= (byte)(state >> 11);
            }
            return new MemoryStream(data, writable: false);
        }
#else
        return stream;
#endif
    }

    /// <summary>The embedded resource for a pose file according to the active cast (with safe fallback).</summary>
    public static string? Find(string[] names, string file)
    {
        var cur = Current;
        if (cur == Male && names.FirstOrDefault(n => n.EndsWith(".male-" + file, StringComparison.OrdinalIgnoreCase)) is { } male) return male;
        if (cur == Female && names.FirstOrDefault(n => n.EndsWith(".alt-" + file, StringComparison.OrdinalIgnoreCase)) is { } female) return female;
        if (names.FirstOrDefault(n => n.EndsWith("." + file, StringComparison.OrdinalIgnoreCase)) is { } direct) return direct;
        return names.FirstOrDefault(n => n.EndsWith(".alt-" + file, StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.EndsWith(".male-" + file, StringComparison.OrdinalIgnoreCase));
    }
}

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIUsageMonitor;

internal enum DockEdge { Right, Left, Top, Bottom }

[JsonConverter(typeof(DockPreferencesJson))]
internal sealed record DockPreferences
{
    public const int MinSize = 70, MaxSize = 150, SizeStep = 10, NormalSize = 100;
    public DockEdge Edge { get; init; } = DockEdge.Right;
    public string? Monitor { get; init; }
    public int Size { get; init; } = NormalSize;
    public bool AutoHide { get; init; }
    public double Right { get; init; } = 0.5;
    public double Left { get; init; } = 0.5;
    public double Top { get; init; } = 0.5;
    public double Bottom { get; init; } = 0.5;

    public double Position => Edge switch { DockEdge.Left => Left, DockEdge.Top => Top, DockEdge.Bottom => Bottom, _ => Right };

    public DockPreferences WithPosition(double position) => Edge switch
    {
        DockEdge.Left => this with { Left = position },
        DockEdge.Top => this with { Top = position },
        DockEdge.Bottom => this with { Bottom = position },
        _ => this with { Right = position }
    };

    public static string Label(DockEdge edge) => edge switch
    {
        DockEdge.Left => "Esquerda", DockEdge.Top => "Topo", DockEdge.Bottom => "Embaixo", _ => "Direita"
    };
}

/// <summary>A bad dock value should not discard the rest of settings.json.</summary>
internal sealed class DockPreferencesJson : JsonConverter<DockPreferences>
{
    public override DockPreferences Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var value = doc.RootElement;
        JsonElement Field(string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
        string? Text(string name) => Field(name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
        double Position(string name) => Field(name) is { ValueKind: JsonValueKind.Number } field && field.TryGetDouble(out var n) && n is >= 0 and <= 1 ? n : 0.5;

        var size = Field(nameof(DockPreferences.Size));
        var validSize = size.ValueKind == JsonValueKind.Number && size.TryGetInt32(out var n)
            && n is >= DockPreferences.MinSize and <= DockPreferences.MaxSize && n % DockPreferences.SizeStep == 0;
        var edge = Text(nameof(DockPreferences.Edge));
        var monitor = Text(nameof(DockPreferences.Monitor))?.Trim();
        return new DockPreferences
        {
            Edge = Enum.GetNames<DockEdge>().Contains(edge, StringComparer.OrdinalIgnoreCase) && Enum.TryParse<DockEdge>(edge, true, out var parsed) ? parsed : DockEdge.Right,
            Monitor = string.IsNullOrEmpty(monitor) ? null : monitor,
            Size = validSize ? size.GetInt32() : DockPreferences.NormalSize,
            AutoHide = Field(nameof(DockPreferences.AutoHide)).ValueKind == JsonValueKind.True,
            Right = Position(nameof(DockPreferences.Right)), Left = Position(nameof(DockPreferences.Left)),
            Top = Position(nameof(DockPreferences.Top)), Bottom = Position(nameof(DockPreferences.Bottom))
        };
    }

    public override void Write(Utf8JsonWriter writer, DockPreferences value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString(nameof(value.Edge), value.Edge.ToString());
        writer.WriteString(nameof(value.Monitor), value.Monitor);
        writer.WriteNumber(nameof(value.Size), value.Size);
        writer.WriteBoolean(nameof(value.AutoHide), value.AutoHide);
        writer.WriteNumber(nameof(value.Right), value.Right);
        writer.WriteNumber(nameof(value.Left), value.Left);
        writer.WriteNumber(nameof(value.Top), value.Top);
        writer.WriteNumber(nameof(value.Bottom), value.Bottom);
        writer.WriteEndObject();
    }
}

internal sealed record DockMonitor(string Id, Rectangle Area, bool Primary)
{
    public string Label => $"Tela {Id.TrimStart('\\', '.').Replace("DISPLAY", "", StringComparison.OrdinalIgnoreCase)}{(Primary ? " (principal)" : "")}";

    public static DockMonitor[] Connected() => Screen.AllScreens.Select(s => new DockMonitor(s.DeviceName, s.WorkingArea, s.Primary)).ToArray();

    public static DockMonitor? Resolve(IReadOnlyList<DockMonitor> monitors, string? requested) =>
        monitors.FirstOrDefault(m => string.Equals(m.Id, requested, StringComparison.OrdinalIgnoreCase))
        ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();

    public float DpiScale
    {
        get
        {
            var handle = MonitorFromPoint(new Point(Area.Left + Area.Width / 2, Area.Top + Area.Height / 2), 2);
            return GetDpiForMonitor(handle, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96f : 1;
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint dpiX, out uint dpiY);
}

/// <summary>Client coordinates use physical pixels. Artwork uses logical units, with the right edge as its reference.</summary>
internal readonly record struct DockLayout(Rectangle Area, DockPreferences Options, float DpiScale, int Cells)
{
    public const int SlimWidth = 9, SlimCell = 44, SlimPad = 9;
    public const float Radius = 178, ItemRadius = 140, Depth = Radius + 4, Span = 2 * Depth;
    public float SlimSpan => 2 * SlimPad + SlimCell * Math.Max(1, Cells);
    public DockEdge Edge => Options.Edge;
    public bool Horizontal => Edge is DockEdge.Top or DockEdge.Bottom;
    private int Along => Horizontal ? Area.Width : Area.Height;
    private int Across => Horizontal ? Area.Height : Area.Width;
    private float MaxSpan => Math.Max(Span, SlimSpan);
    public float Scale => Math.Min(DpiScale * Options.Size / 100f, Math.Min(Along / MaxSpan, Across / Depth));
    private int TravelStart => (Horizontal ? Area.Left : Area.Top) + SpanPixels(MaxSpan) / 2;
    private int Travel => Along - SpanPixels(MaxSpan);
    public int Center => TravelStart + (int)Math.Round(Options.Position * Travel);

    private int Pixels(float logical) => (int)Math.Ceiling(logical * Scale);
    private int SpanPixels(float logical) => Math.Min(Along, Pixels(logical));
    public int Axis(Point p) => Horizontal ? p.X : p.Y;
    public double PositionAfterDrag(int initialCenter, Point start, Point current) =>
        Travel <= 0 ? Options.Position : Math.Clamp((initialCenter + Axis(current) - Axis(start) - TravelStart) / (double)Travel, 0, 1);

    public Rectangle Bounds(bool wide)
    {
        var depth = Math.Min(Across, Pixels(wide ? Depth : SlimWidth));
        var span = SpanPixels(wide ? Span : SlimSpan);
        var start = Center - span / 2;
        return Edge switch
        {
            DockEdge.Left => new(Area.Left, start, depth, span),
            DockEdge.Top => new(start, Area.Top, span, depth),
            DockEdge.Bottom => new(start, Area.Bottom - depth, span, depth),
            _ => new(Area.Right - depth, start, depth, span)
        };
    }

    public PointF Orient(float x, float y, float depth) => Edge switch
    {
        DockEdge.Left => new(depth - x, y), DockEdge.Top => new(y, depth - x), DockEdge.Bottom => new(y, x), _ => new(x, y)
    };

    public PointF DiscCenter => Orient(Depth, Depth, Depth);

    public PointF ItemCenter(int index)
    {
        var count = Math.Max(1, Cells);
        var step = count > 1 ? Math.Min(36f, 150f / (count - 1)) : 0;
        var delta = ((count - 1) / 2f - index) * step * MathF.PI / 180f;
        return Orient(Depth - ItemRadius * MathF.Cos(delta), Depth - ItemRadius * MathF.Sin(delta), Depth);
    }

    public int Hit(Point client, bool wide)
    {
        var x = client.X / Scale;
        var y = client.Y / Scale;
        if (!wide)
        {
            var track = (Horizontal ? x : y) - SlimPad;
            return track >= 0 && track < Cells * SlimCell ? (int)(track / SlimCell) : -1;
        }
        for (var i = 0; i < Cells; i++)
            if (Near(ItemCenter(i), x, y, 31)) return i;
        return -1;
    }

    public bool Contains(Point screen, Rectangle bounds, bool wide) => bounds.Contains(screen) && (!wide ||
        Near(DiscCenter, (screen.X - bounds.Left) / Scale, (screen.Y - bounds.Top) / Scale, Radius + 6));

    private static bool Near(PointF center, float x, float y, float radius) =>
        (x - center.X) * (x - center.X) + (y - center.Y) * (y - center.Y) <= radius * radius;

    public DockFlyoutAnchor Flyout(int index, Rectangle dock, bool wide)
    {
        var center = wide ? ItemCenter(index) : Orient(SlimWidth / 2f, SlimPad + (index + 0.5f) * SlimCell, SlimWidth);
        return new(Area, dock, new Point(dock.X + (int)(center.X * Scale), dock.Y + (int)(center.Y * Scale)), Edge, DpiScale);
    }
}

internal readonly record struct DockFlyoutAnchor(Rectangle Area, Rectangle Dock, Point Gauge, DockEdge Edge, float DpiScale)
{
    public (Rectangle Bounds, float Scale) Place(Size content)
    {
        var gap = Math.Max(1, (int)Math.Round(2 * DpiScale));
        var free = Edge switch
        {
            DockEdge.Left => Rectangle.FromLTRB(Dock.Right + gap, Area.Top, Area.Right, Area.Bottom),
            DockEdge.Top => Rectangle.FromLTRB(Area.Left, Dock.Bottom + gap, Area.Right, Area.Bottom),
            DockEdge.Bottom => Rectangle.FromLTRB(Area.Left, Area.Top, Area.Right, Dock.Top - gap),
            _ => Rectangle.FromLTRB(Area.Left, Area.Top, Dock.Left - gap, Area.Bottom)
        };
        if (free.Width < 1 || free.Height < 1) free = Area;
        var margin = (int)Math.Round(8 * DpiScale);
        // Keep the monitor's outer edges clear, with only a small gap between card and dock.
        var padded = Rectangle.Intersect(free, Rectangle.Inflate(Area, -margin, -margin));
        if (padded.Width > 0 && padded.Height > 0) free = padded;
        var scale = Math.Min(DpiScale, Math.Min(free.Width / (float)content.Width, free.Height / (float)content.Height));
        var width = Math.Min(free.Width, (int)Math.Ceiling(content.Width * scale));
        var height = Math.Min(free.Height, (int)Math.Ceiling(content.Height * scale));
        var x = Edge switch { DockEdge.Right => free.Right - width, DockEdge.Left => free.Left, _ => Gauge.X - width / 2 };
        var y = Edge switch { DockEdge.Bottom => free.Bottom - height, DockEdge.Top => free.Top, _ => Gauge.Y - height / 2 };
        return (new Rectangle(Math.Clamp(x, free.Left, free.Right - width), Math.Clamp(y, free.Top, free.Bottom - height), width, height), scale);
    }
}

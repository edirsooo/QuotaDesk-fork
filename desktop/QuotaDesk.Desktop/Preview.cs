using System.Buffers.Binary;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>
/// Avalonia without a screen (Avalonia.Headless drawing with Skia): what the modes that only produce files run on.
/// No window ever reaches the desktop, on any system.
/// </summary>
internal static class Offscreen
{
    private static bool _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        App.Start = null;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();
    }

    /// <summary>The panel painted straight onto a picture of <paramref name="scale"/> pixels per unit.</summary>
    public static RenderTargetBitmap Paint(PanelModel model, PanelState state, double scale)
    {
        var size = PanelPainter.SizeFor(model.Cards.Count);
        var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale)), new Vector(96, 96));
        using (var g = bitmap.CreateDrawingContext())
        using (g.PushTransform(Matrix.CreateScale(scale, scale)))
            PanelPainter.Paint(g, model, state, scale);
        return bitmap;
    }

    /// <summary>
    /// Renders any window in memory (no desktop window) at <paramref name="scale"/> pixels per unit, and closes it.
    /// Falls back to direct painting for <see cref="PanelView"/> (or RenderTargetBitmap for any other window) when
    /// headless frame capture cannot deliver the requested size.
    /// </summary>
    public static (Bitmap Picture, string How) Capture(Window window, double scale = 1)
    {
        Start();
        Bitmap? picture = null;
        var how = "janela em memória";
        Size? expected = window.Content is PanelView panelView ? PanelPainter.SizeFor(panelView.Model.Cards.Count) : null;
        try
        {
            window.Show();
            if (Math.Abs(scale - 1) > 0.001) window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            picture = window.CaptureRenderedFrame();
            if (expected is { } exp && picture is not null)
            {
                var (wantW, wantH) = ((int)Math.Round(exp.Width * scale), (int)Math.Round(exp.Height * scale));
                if (picture.PixelSize.Width != wantW || picture.PixelSize.Height != wantH)
                {
                    how = $"pintura direta (a janela deu {picture.PixelSize.Width}x{picture.PixelSize.Height})";
                    picture.Dispose();
                    picture = null;
                }
            }
            if (picture is null)
            {
                if (window.Content is PanelView pv)
                {
                    if (how == "janela em memória") how = "pintura direta";
                    picture = Paint(pv.Model, pv.State, scale);
                }
                else
                {
                    var w = window.ClientSize.Width > 0 ? window.ClientSize.Width : window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
                    var h = window.ClientSize.Height > 0 ? window.ClientSize.Height : window.Bounds.Height > 0 ? window.Bounds.Height : window.Height;
                    if (double.IsNaN(w) || w <= 0) w = 520;
                    if (double.IsNaN(h) || h <= 0) h = 360;
                    var rtb = new RenderTargetBitmap(new PixelSize((int)Math.Round(w * scale), (int)Math.Round(h * scale)), new Vector(96 * scale, 96 * scale));
                    rtb.Render(window);
                    picture = rtb;
                    how = "pintura direta";
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            Console.Error.WriteLine("previa: a janela em memória falhou (" + ex.Message + ")");
            if (window.Content is PanelView pv)
            {
                how = "pintura direta";
                picture = Paint(pv.Model, pv.State, scale);
            }
            else throw;
        }
        finally
        {
            try { window.Close(); } catch (Exception) { }
            Dispatcher.UIThread.RunJobs();
        }
        return (picture, how);
    }

    /// <summary>How many different colours a picture has (a blank or failed drawing has one or two).</summary>
    public static int Colours(Bitmap bitmap, PixelRect? area = null)
    {
        var region = area ?? new PixelRect(bitmap.PixelSize);
        var (w, h) = (region.Width, region.Height);
        var pixels = new byte[w * h * 4];
        var pinned = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bitmap.CopyPixels(region, pinned.AddrOfPinnedObject(), pixels.Length, w * 4); }
        finally { pinned.Free(); }
        var seen = new HashSet<uint>();
        for (var i = 0; i < pixels.Length; i += 4) seen.Add(BitConverter.ToUInt32(pixels, i));
        return seen.Count;
    }
}

/// <summary>
/// "--preview arquivo.png [--home pasta] [--scale 1|1.5|2] [--com-modulos]": the panel of the real app (the same
/// control, in a window that exists only in memory) rendered to a PNG. With "--home" the picture comes from that
/// folder of sample data; without it, from the user's own files, read without changing anything.
/// </summary>
internal static class Preview
{
    public static int Run(string png, string? home, double scale, DateTimeOffset? clock, bool withModules = false)
    {
        // Read before Avalonia takes this thread, and off it: the reading waits on tasks of its own.
        var folder = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var model = Task.Run(() => Board.SampleAsync(folder, clock)).GetAwaiter().GetResult();
        Offscreen.Start();
        if (withModules)
        {
            Modules.UseSettings(Modules.LoadSettings());
            model = Modules.Dress(model);
        }

        var view = new PanelView { Model = model };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight, WindowDecorations = WindowDecorations.None, Background = Look.Brush(Look.Bg) };
        using var picture = Offscreen.Capture(window, scale) is var (captured, how) ? captured : throw new InvalidOperationException("Falha ao capturar prévia");

        var path = Path.GetFullPath(png);
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        picture.Save(path, PngBitmapEncoderOptions.Default);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"previa: {path} · {picture.PixelSize.Width}x{picture.PixelSize.Height} · escala {scale} · {model.Cards.Count} cartoes · {how}"));
        foreach (var agent in model.Agents)
            Console.WriteLine($"  {agent.Id}: {AIUsageMonitor.StateText.Label(agent.State)} · {agent.Quota.Windows.Count} janela(s)" +
                              (agent.Quota.Error is { Length: > 0 } error ? $" · {error}" : ""));
        return 0;
    }
}

/// <summary>
/// "--icns origem.png saida.icns": the macOS icon file, made here so that packing does not need a Mac. Sizes up to the
/// source's own are scaled from it; the two larger ones are drawn by the app's own mark, which is the same picture.
/// </summary>
internal static class Icns
{
    // The entries macOS reads as PNG: 16@2x, 32@2x, 128, 128@2x, 256, 256@2x, 512, 512@2x.
    private static readonly (string Type, int Size)[] Entries =
        [("ic11", 32), ("ic12", 64), ("ic07", 128), ("ic13", 256), ("ic08", 256), ("ic14", 512), ("ic09", 512), ("ic10", 1024)];

    public static int Run(string sourcePng, string output)
    {
        Offscreen.Start();
        var path = Path.GetFullPath(output);
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, Build(sourcePng));
        Console.WriteLine($"icns: {path} · {new FileInfo(path).Length} bytes · {Entries.Length} tamanhos");
        return 0;
    }

    internal static byte[] Build(string? sourcePng)
    {
        using var source = sourcePng is not null && File.Exists(sourcePng) ? new Bitmap(sourcePng) : null;
        var pictures = new Dictionary<int, byte[]>();
        foreach (var (_, size) in Entries)
        {
            if (pictures.ContainsKey(size)) continue;
            using var picture = source is not null && size <= source.PixelSize.Width
                ? source.CreateScaledBitmap(new PixelSize(size, size), BitmapInterpolationMode.HighQuality)
                : Mark.Render(size, Mark.Logo);
            using var png = new MemoryStream();
            picture.Save(png, PngBitmapEncoderOptions.Default);
            pictures[size] = png.ToArray();
        }

        using var file = new MemoryStream();
        Span<byte> number = stackalloc byte[4];
        file.Write("icns"u8);
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)(8 + Entries.Sum(e => 8 + pictures[e.Size].Length)));
        file.Write(number);
        foreach (var (type, size) in Entries)
        {
            file.Write(System.Text.Encoding.ASCII.GetBytes(type));
            BinaryPrimitives.WriteUInt32BigEndian(number, (uint)(8 + pictures[size].Length));
            file.Write(number);
            file.Write(pictures[size]);
        }
        return file.ToArray();
    }
}

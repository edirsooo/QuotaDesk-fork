using System.Drawing.Imaging;

namespace AIUsageMonitor;

internal static class DockChecks
{
    public static void Run(string folder, Action<string, bool> check)
    {
        var path = Path.Combine(folder, "dock-settings.json");
        File.WriteAllText(path, """{"SideDock":false,"PcName":"Anterior"}""");
        var old = AppSettings.Load(path);
        check("dock: arquivo antigo preserva visibilidade e usa direita, 100%, principal e posição central", !old.SideDock && old.PcName == "Anterior" && old.Dock == new DockPreferences());
        File.WriteAllText(path, """{"SideDock":false,"PcName":"Válido","Dock":{"Edge":"Diagonal","Size":"150","Monitor":[],"AutoHide":1,"Left":0.2,"Right":-1,"Top":1e999,"Bottom":{}}}""");
        var invalid = AppSettings.Load(path);
        check("dock: campos inválidos caem no padrão sem perder as demais preferências", invalid.PcName == "Válido" && !invalid.SideDock && invalid.Dock == new DockPreferences { Left = 0.2 });
        File.WriteAllText(path, """{"PcName":"Válido","Dock":null}""");
        check("dock: bloco nulo usa os padrões", AppSettings.Load(path).Dock == new DockPreferences());
        var saved = AppSettings.Load(path);
        saved.Dock = new() { Edge = DockEdge.Bottom, Size = 130, Monitor = @"\\.\DISPLAY2", AutoHide = true, Left = 0.1, Right = 0.2, Top = 0.3, Bottom = 0.75 };
        check("dock: preferências e quatro posições sobrevivem ao save/load", saved.Save() && AppSettings.Load(path).Dock == saved.Dock);

        var primary = new DockMonitor(@"\\.\DISPLAY1", new Rectangle(0, 0, 1440, 852), true);
        var other = new DockMonitor(@"\\.\DISPLAY2", new Rectangle(-1080, -120, 1080, 1850), false);
        check("dock: automático pega a tela principal e seleção usa a tela pedida",
            DockMonitor.Resolve([other, primary], null) == primary && DockMonitor.Resolve([primary, other], saved.Dock.Monitor) == other);
        check("dock: tela desconectada cai na principal e retorna à escolhida quando reconecta",
            DockMonitor.Resolve([primary], saved.Dock.Monitor) == primary && DockMonitor.Resolve([primary, other], saved.Dock.Monitor) == other);

        foreach (var edge in Enum.GetValues<DockEdge>())
        foreach (var dpi in new[] { 1f, 1.5f })
        foreach (var area in new[] { primary.Area, other.Area, new Rectangle(80, 140, 800, 560) })
        {
            for (var size = DockPreferences.MinSize; size <= DockPreferences.MaxSize; size += DockPreferences.SizeStep)
            {
                var options = new DockPreferences { Edge = edge, Size = size };
                var good = new[] { 0d, 0.5, 1d }.All(p =>
                {
                    var layout = new DockLayout(area, options.WithPosition(p), dpi, 6);
                    var open = layout.Bounds(true);
                    var slim = layout.Bounds(false);
                    var axis = layout.Horizontal ? open.X + open.Width / 2 : open.Y + open.Height / 2;
                    var slimAxis = layout.Horizontal ? slim.X + slim.Width / 2 : slim.Y + slim.Height / 2;
                    var depth = layout.Horizontal ? open.Height : open.Width;
                    var slimDepth = layout.Horizontal ? slim.Height : slim.Width;
                    var expectedScale = Math.Min(dpi * size / 100f, (layout.Horizontal ? area.Width : area.Height) / DockLayout.Span);
                    var aligned = edge switch
                    {
                        DockEdge.Left => open.Left == area.Left && slim.Left == area.Left,
                        DockEdge.Top => open.Top == area.Top && slim.Top == area.Top,
                        DockEdge.Bottom => open.Bottom == area.Bottom && slim.Bottom == area.Bottom,
                        _ => open.Right == area.Right && slim.Right == area.Right
                    };
                    var fits = Enumerable.Range(0, layout.Cells).All(i =>
                    {
                        var anchor = layout.Flyout(i, open, true);
                        var slimAnchor = layout.Flyout(i, slim, false);
                        var openHit = layout.Hit(new Point(anchor.Gauge.X - open.X, anchor.Gauge.Y - open.Y), true);
                        var slimHit = layout.Hit(new Point(slimAnchor.Gauge.X - slim.X, slimAnchor.Gauge.Y - slim.Y), false);
                        return openHit == i && slimHit == i && new[] { new Size(330, 380), new Size(330, 720) }.All(content =>
                        {
                            var (card, scale) = anchor.Place(content);
                            var inward = edge switch
                            {
                                DockEdge.Left => card.Left > open.Right,
                                DockEdge.Top => card.Top > open.Bottom,
                                DockEdge.Bottom => card.Bottom < open.Top,
                                _ => card.Right < open.Left
                            };
                            return area.Contains(card) && inward && scale > 0 && scale <= dpi;
                        });
                    });
                    return area.Contains(open) && area.Contains(slim) && aligned && axis == slimAxis && fits
                        && depth == (int)Math.Ceiling(DockLayout.Depth * expectedScale)
                        && slimDepth == (int)Math.Ceiling(DockLayout.SlimWidth * expectedScale);
                });
                check($"dock {edge}: DPI {dpi * 100:0}%, tamanho {size}% em {area.Width}×{area.Height} ({area.X},{area.Y})", good);
            }
        }

        foreach (var edge in Enum.GetValues<DockEdge>())
        {
            var options = saved.Dock with { Edge = edge };
            var layout = new DockLayout(other.Area, options, 1.5f, 6);
            var start = new Point(100, 100);
            var end = layout.Horizontal ? new Point(178, -200) : new Point(-200, 178);
            var moved = options.WithPosition(layout.PositionAfterDrag(layout.Center, start, end));
            var after = layout with { Options = moved };
            var parallel = layout.Horizontal ? new Point(10000, -10000) : new Point(-10000, 10000);
            check($"dock {edge}: arraste move só no eixo da borda, para nos limites e preserva as outras posições",
                Math.Abs(after.Center - layout.Center - 78) <= 1 && after.Options != options && moved.WithPosition(options.Position) == options
                && layout.PositionAfterDrag(layout.Center, start, parallel) == 1
                && layout.PositionAfterDrag(layout.Center, parallel, start) == 0);
        }

        using var dock = new DockForm();
        var sample = DockPreview.SampleAgents(DateTimeOffset.Now);
        var auto = new DockLayout(primary.Area, new DockPreferences { AutoHide = true }, 1, sample.Length);
        using var hidden = dock.SnapshotDock(sample, false, null, auto, false);
        using var revealed = dock.SnapshotDock(sample, false, null, auto, true);
        check("dock: ocultação em repouso deixa região transparente e permite abrir na borda",
            hidden.GetPixel(hidden.Width / 2, hidden.Height / 2).A == 0 && revealed.GetPixel(revealed.Width - 2, revealed.Height / 2).A > 0
            && auto.Contains(new Point(auto.Area.Right - 1, auto.Center), auto.Bounds(false), false));
    }
}

internal static class DockPreview
{
    internal static AgentStatus[] SampleAgents(DateTimeOffset now)
    {
        AgentStatus Agent(string id, string name, params LimitWindow[] windows) =>
            new(id, name, ActivityState.Idle, false, "", "", new ProviderSnapshot(name, windows, now));
        LimitWindow Week(int percent) => new("Semanal", percent, now.AddDays(3), WindowKind.Weekly);
        LimitWindow Five(int percent) => new("5 horas", percent, now.AddHours(2), WindowKind.FiveHour);
        return [
            Agent("claude", "Claude Code", Five(34), Week(67)),
            Agent("codex", "Codex", Five(46), Week(81)),
            Agent("antigravity", "Antigravity", Week(44)),
            Agent("creative", "Criativos", new LimitWindow("Ciclo", 29, now.AddDays(8), WindowKind.Monthly))
        ];
    }

    public static void Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        var agents = SampleAgents(now);
        var todo = TodoView.Empty with { Done = 3, Total = 5, NextTime = "16:00" };
        var pc = new PcSnapshot(now, 63, null, 69, true, "GPU", 38, 58, 3200, 8000, null, 0, 13, 32,
            [new("C", 480, 180, null, null, 3), new("E", 1900, 770, null, null, 17)], false, null,
            [new("Blender", 1, 29, 3400, 21), new("Chrome", 8, 11, 2700, 2)], [], [], null, [], PcVerdict.Busy);
        var history = Enumerable.Range(0, 40).Select(i => new PcSample(now.AddSeconds(i * 15 - 600), 43 + 17 * Math.Sin(i / 6f), 38, 41, 69, 58, 0)).ToArray();
        using var dock = new DockForm { PcName = "Meu PC" };
        using var quota = new QuotaFlyout();
        using var computer = new PcFlyout { PcName = "Meu PC" };
        foreach (var edge in Enum.GetValues<DockEdge>())
        foreach (var dpi in new[] { 1f, 1.5f })
        {
            var area = new Rectangle(0, 0, 1440, 900 - (int)(40 * dpi));
            var layout = new DockLayout(area, new DockPreferences { Edge = edge }, dpi, agents.Length + 2);
            var name = $"{DockPreferences.Label(edge).ToLowerInvariant()}-{dpi * 100:0}";
            Save("fechado", false, -1);
            Save("aberto", true, 1);
            Save("pc", true, layout.Cells - 1);

            void Save(string state, bool open, int hover)
            {
                using var desktop = new Bitmap(1440, 900);
                using var g = Graphics.FromImage(desktop);
                g.Clear(Color.FromArgb(57, 65, 79));
                using var taskbar = new SolidBrush(Color.FromArgb(32, 37, 46));
                g.FillRectangle(taskbar, 0, area.Bottom, desktop.Width, desktop.Height - area.Bottom);
                var bounds = layout.Bounds(open);
                using var art = dock.SnapshotDock(agents, true, pc, layout, open, hover, todo);
                g.DrawImageUnscaled(art, bounds.Location);
                if (open)
                {
                    var anchor = layout.Flyout(hover, bounds, true);
                    using var card = state == "pc" ? computer.Snapshot(pc, history, new PcLimits(85, 97, 90, 50), anchor) : quota.Snapshot(agents[hover], anchor);
                    var content = state == "pc" ? computer.ContentSize : quota.ContentSize;
                    g.DrawImageUnscaled(card, anchor.Place(content).Bounds.Location);
                }
                desktop.Save(Path.Combine(folder, $"{name}-{state}.png"), ImageFormat.Png);
            }
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace QuotaDesk.Desktop.Modulos.Exemplo;

/// <summary>
/// The smallest module that goes through every seam: a card, a window, an entry in the menus, a resource and checks of
/// its own. <see cref="InApp"/> is false, so it exists only for "--preview-modulo exemplo" and "--selftest".
/// </summary>
internal sealed class ExemploModule : Module
{
    private readonly ExemploCard _card = new();
    private ModuleHost? _host;

    public override string Id => "exemplo";
    public override string Name => "Exemplo";
    public override int Order => 1000;
    public override bool InApp => false;

    public override void Start(ModuleHost host) => _host = host;

    public override IEnumerable<ModuleMenuItem> MenuItems() =>
        [new ModuleMenuItem("Exemplo…", () => _host?.ShowWindow("exemplo", Build))];

    public override IEnumerable<ModuleCard> Cards() => [_card];

    /// <summary>No variant: the panel with the card. "janela": the window.</summary>
    public override Window? PreviewWindow(ModulePreview context) => context.Variant == "janela" ? Build() : null;

    private static Window Build()
    {
        var window = new KitWindow("Exemplo", "Um módulo mínimo, só para provar o caminho", 520);
        window.Body.Children.Add(Kit.Line(Modules.ResourceText("exemplo", "texto.txt")?.Trim() ?? "(recurso não encontrado)"));
        window.Body.Children.Add(Kit.Section("Opções"));
        var box = new StackPanel { Spacing = 10 };
        box.Children.Add(Kit.Check("Uma opção ligada", true, _ => true));
        box.Children.Add(Kit.CheckRow("Uma opção desligada", "Com uma linha que explica o que ela faz.", false, _ => true));
        window.Body.Children.Add(Kit.Box(box));
        window.Footer.Children.Add(Kit.Button("Fechar", window.Close));
        window.Footer.Children.Add(Kit.Button("Ação principal", () => { }, primary: true));
        return window;
    }

    public override void SelfTest(ModuleChecks checks)
    {
        checks.Check("recurso embutido é lido", Modules.ResourceText("exemplo", "texto.txt") is { Length: > 10 });
        checks.Check("pasta de trabalho existe e está vazia", Directory.Exists(checks.Work) && !Directory.EnumerateFileSystemEntries(checks.Work).Any());
        using (var picture = checks.Picture(Build()))
            checks.Check("janela desenhada em memória", checks.Colours(picture) > 100, $"{checks.Colours(picture)} cores");
        if (checks.Sample is not { } sample) return;
        using (var panel = checks.Panel(sample, [_card]))
            checks.Check("painel com o cartão a mais", panel.PixelSize.Width == 1178 && checks.Colours(panel) > 200, $"{panel.PixelSize.Width} px");
    }

    private sealed class ExemploCard : ModuleCard
    {
        public override string Id => "exemplo";
        public override string Name => "Exemplo";
        public override Color Accent => Look.Purple;
        public override string Details(DateTimeOffset now) => "Cartão de exemplo";

        public override void Paint(DrawingContext g, Rect card, CardContext context)
        {
            CardKit.Header(g, card, Name, Accent, "Livre", Look.Green, false, context.Pulse,
                (c, room) => c.DrawEllipse(Look.Brush(Accent), null, room.Center, 11, 11));
            using (CardKit.Body(g))
            {
                var x = card.X + CardKit.Inset;
                var right = card.Right - CardKit.Inset;
                Look.OnBaseline(g, "Uma medida", 15, true, CardKit.SoftInk, x, card.Y + CardKit.TitleBaseline);
                Look.OnBaselineRight(g, "42%", 18, true, CardKit.TitleInk, right, card.Y + CardKit.TitleBaseline);
                CardKit.Meter(g, new Rect(x, card.Y + 118, right - x, 8), 42, Accent);
                CardKit.Badge(g, "EXEMPLO", 12, Accent, right, card.Y + 177);
                var box = CardKit.FooterRect(card);
                CardKit.FooterBox(g, box);
                Look.OnBaseline(g, "RODAPÉ", 11.5, true, CardKit.FooterLabelInk, box.X + 16, box.Y + 19);
                Look.OnBaseline(g, "texto do rodapé", 14, true, CardKit.TitleInk, box.X + 16, box.Bottom - 11);
            }
        }
    }
}

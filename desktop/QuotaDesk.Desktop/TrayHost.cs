using System.Globalization;
using Avalonia;
using Avalonia.Controls;

namespace QuotaDesk.Desktop;

/// <summary>
/// The icon in the tray (Linux) or in the menu bar (macOS) and its menu. The icon is the QuotaDesk mark with one
/// gauge per tool, redrawn only when a gauge moves. On macOS a click on the icon opens the menu, so "Abrir painel" is
/// its first item; where the desktop reports the click itself (Linux), a click shows or hides the panel.
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private readonly TrayIcon _icon;
    private readonly NativeMenu _menu = new();
    private readonly NativeMenuItem _start = new("Iniciar com o sistema") { ToggleType = MenuItemToggleType.CheckBox };
    private readonly int _size = OperatingSystem.IsMacOS() ? 64 : 48;
    private string _drawn = "";

    /// <summary>"open", "toggle", "refresh", "connect", "autostart" or "quit".</summary>
    public event Action<string>? Command;

    public TrayHost(Application app)
    {
        _start.Click += (_, _) => Command?.Invoke("autostart");
        RebuildMenu();
        // The check follows the file, which the user may have removed by hand since the last look, and module items refresh too.
        _menu.Opening += (_, _) => RebuildMenu();

        _icon = new TrayIcon
        {
            Icon = new WindowIcon(Mark.Render(_size, Mark.Logo)),
            ToolTipText = "QuotaDesk",
            Menu = _menu,
            IsVisible = true
        };
        _icon.Clicked += (_, _) => Command?.Invoke("toggle");
        TrayIcon.SetIcons(app, [_icon]);
    }

    /// <summary>Rebuilds the tray menu so modules' entries and checkmarks stay current.</summary>
    public void RefreshMenu() => RebuildMenu();

    private void RebuildMenu()
    {
        _menu.Items.Clear();
        _menu.Items.Add(Item("Abrir painel", "open"));
        _menu.Items.Add(Item("Abrir Central", "central"));
        _menu.Items.Add(Item("Atualizar agora", "refresh"));
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(Item("Conectar o Claude Code…", "connect"));

        var extras = Modules.MenuItems();
        if (extras.Count > 0)
        {
            _menu.Items.Add(new NativeMenuItemSeparator());
            foreach (var extra in extras)
            {
                var item = new NativeMenuItem(extra.Header);
                if (extra.Checked is { } isChecked)
                {
                    item.ToggleType = MenuItemToggleType.CheckBox;
                    item.IsChecked = Modules.EvalGuarded($"Menu {extra.Header}: estado", isChecked, false);
                }
                if (extra.Enabled is { } isEnabled)
                    item.IsEnabled = Modules.EvalGuarded($"Menu {extra.Header}: ativo", isEnabled, true);
                var click = extra.Click;
                item.Click += (_, _) => Modules.RunGuarded($"Menu {extra.Header}: clique", click);
                _menu.Items.Add(item);
            }
        }

        _menu.Items.Add(new NativeMenuItemSeparator());
        SyncAutostart();
        _menu.Items.Add(_start);
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(Item("Sair", "quit"));
    }

    private NativeMenuItem Item(string header, string command)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => Command?.Invoke(command);
        return item;
    }

    /// <summary>What is known now, and the file looked at again without holding the menu.</summary>
    public void SyncAutostart()
    {
        _start.IsEnabled = Autostart.Available;
        _start.IsChecked = Autostart.Known;
        Autostart.Look(on => _start.IsChecked = on);
    }

    internal NativeMenuItem AutostartItemForTests => _start;

    /// <summary>The gauges and the hint follow the picture. Called on the screen's thread.</summary>
    public void Update(PanelModel model)
    {
        var gauges = Mark.Gauges(model);
        var key = string.Join("|", gauges.Select(g => g.Remaining is { } left ? Math.Round(left).ToString(CultureInfo.InvariantCulture) : "-"));
        if (key == _drawn) return;
        _drawn = key;
        _icon.Icon = new WindowIcon(Mark.Render(_size, gauges.Count == 0 ? Mark.Logo : gauges));
        _icon.ToolTipText = Hint(model);
    }

    /// <summary>"QuotaDesk · restante: Codex 66% · Claude Code 52%".</summary>
    internal static string Hint(PanelModel model)
    {
        var parts = model.Agents.Select(a => (a.Name, Left: Mark.Tightest(a, model.Now))).Where(p => p.Left is not null)
            .Select(p => $"{p.Name} {Math.Round(p.Left!.Value).ToString(CultureInfo.InvariantCulture)}%").ToArray();
        return parts.Length == 0 ? "QuotaDesk" : "QuotaDesk · restante: " + string.Join(" · ", parts);
    }

    public void Dispose()
    {
        _icon.IsVisible = false;
        _icon.Dispose();
    }
}

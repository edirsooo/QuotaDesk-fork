using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace QuotaDesk.Desktop.Modulos.Configuracoes;

/// <summary>
/// Settings window for macOS and Linux (stage 2): card order/visibility, notices, refresh intervals,
/// start with the system, and floating-panel behaviour. Shows only options that work in this app.
/// </summary>
internal sealed class ConfiguracoesWindow : KitWindow
{
    private readonly ISettingsBackend _backend;
    private readonly Border _warningBox;
    private readonly TextBlock _warningText;
    private readonly StackPanel _cardsList = new() { Spacing = 6 };
    private readonly Button _resetCardsButton;
    private readonly CheckBox? _pcMonitorCheck;
    private readonly CheckBox _notifyRenewalsCheck;
    private readonly CheckBox _notifyPlanChangesCheck;
    private readonly CheckBox? _notifyPcAlertsCheck;
    private readonly CheckBox _autostartCheck;
    private readonly CheckBox _closeOutsideCheck;
    private readonly ComboBox _visibleCombo;
    private readonly ComboBox _hiddenCombo;

    private IReadOnlyList<int> _visibleOptions = [];
    private IReadOnlyList<int> _hiddenOptions = [];
    private int _visibleSeconds;
    private int _hiddenSeconds;
    private bool _syncing, _closed;
    private int _saving;

    // Test hooks for SelfTest (in-memory verification of real controls without opening a desktop window).
    private readonly Dictionary<string, CardRowControls> _cardRows = new(StringComparer.Ordinal);

    internal sealed record CardRowControls(CheckBox Toggle, Button Up, Button Down);

    internal string WarningMessage => _warningBox.IsVisible ? _warningText.Text ?? "" : "";
    internal IReadOnlyDictionary<string, CardRowControls> CardRowsForTests => _cardRows;
    internal Button ResetCardsButtonForTests => _resetCardsButton;
    internal CheckBox NotifyRenewalsCheckForTests => _notifyRenewalsCheck;
    internal CheckBox? NotifyPcAlertsCheckForTests => _notifyPcAlertsCheck;
    internal CheckBox CloseOutsideCheckForTests => _closeOutsideCheck;
    internal CheckBox AutostartCheckForTests => _autostartCheck;
    internal CheckBox? PcMonitorCheckForTests => _pcMonitorCheck;
    internal ComboBox VisibleIntervalComboForTests => _visibleCombo;
    internal ComboBox HiddenIntervalComboForTests => _hiddenCombo;

    public ConfiguracoesWindow(ISettingsBackend backend, string? initialWarning = null)
        : base("Configurações", "Cartões do painel, avisos, atualização e comportamento", 780)
    {
        _backend = backend;
        Body.Spacing = 10;

        // Warning banner (collapsed until a save fails or a rule refuses an action).
        _warningText = Kit.Text("", 13, Look.Ink);
        _warningBox = new Border
        {
            Background = Look.Brush(Look.Rgb(48, 36, 18)),
            BorderBrush = Look.Brush(Look.Amber),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10),
            Child = _warningText,
            IsVisible = false
        };
        Body.Children.Add(_warningBox);

        // 1. Cards section
        _resetCardsButton = CompactButton("Restaurar padrão", OnResetCards, minWidth: 132);
        var cardsHeader = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 0) };
        var cardsHeading = Kit.Text("Cartões do painel", 15, Look.Ink, true);
        cardsHeading.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(cardsHeading, Dock.Left);
        DockPanel.SetDock(_resetCardsButton, Dock.Right);
        cardsHeader.Children.Add(cardsHeading);
        cardsHeader.Children.Add(_resetCardsButton);
        Body.Children.Add(cardsHeader);

        var cardsBoxContent = new StackPanel { Spacing = 6 };
        cardsBoxContent.Children.Add(Kit.Hint("Marque os cartões que aparecem e ajuste a ordem. Pelo menos um precisa ficar visível."));
        _cardsList.Spacing = 5;
        cardsBoxContent.Children.Add(_cardsList);

        if (_backend.HasPcModule)
        {
            cardsBoxContent.Children.Add(new Border { Height = 1, Background = Look.Brush(Look.Edge), Margin = new Thickness(0, 4, 0, 2) });
            var (pcRow, pcCheck) = BuildCheckRow(
                "Monitorar o computador",
                "Mostra o cartão Computador no painel com CPU, memória, disco e GPU.",
                _backend.Settings.PcMonitor,
                on => SavePcMonitor(on));
            _pcMonitorCheck = pcCheck;
            cardsBoxContent.Children.Add(pcRow);
        }
        Body.Children.Add(Kit.Box(cardsBoxContent));

        // 2. Notices section (only options backed by active modules in this stage; no dead options)
        Body.Children.Add(Kit.Section("Avisos"));
        var noticesGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*, 20, *"),
            RowDefinitions = _backend.HasPcModule
                ? new RowDefinitions("Auto, 8, Auto")
                : new RowDefinitions("Auto")
        };

        var (renewalsRow, renewalsCheck) = BuildCheckRow(
            "Cota renovada",
            "Quando uma janela de 5 horas ou semanal renova.",
            _backend.Settings.NotifyRenewals,
            on => SaveBool(s => s.NotifyRenewals = on));
        _notifyRenewalsCheck = renewalsCheck;
        Grid.SetColumn(renewalsRow, 0);
        Grid.SetRow(renewalsRow, 0);

        var (planRow, planCheck) = BuildCheckRow(
            "Mudança de plano",
            "Novo limite, janela que muda ou conta sem leitura.",
            _backend.Settings.NotifyPlanChanges,
            on => SaveBool(s => s.NotifyPlanChanges = on));
        _notifyPlanChangesCheck = planCheck;
        Grid.SetColumn(planRow, 2);
        Grid.SetRow(planRow, 0);

        noticesGrid.Children.Add(renewalsRow);
        noticesGrid.Children.Add(planRow);

        if (_backend.HasPcModule)
        {
            var (pcAlertsRow, pcAlertsCheck) = BuildCheckRow(
                "Problemas do computador",
                "Calor, memória ou disco no limite por minutos.",
                _backend.Settings.NotifyPcAlerts,
                on => SaveBool(s => s.NotifyPcAlerts = on));
            _notifyPcAlertsCheck = pcAlertsCheck;
            Grid.SetColumn(pcAlertsRow, 0);
            Grid.SetRow(pcAlertsRow, 2);
            Grid.SetColumnSpan(pcAlertsRow, 3);
            noticesGrid.Children.Add(pcAlertsRow);
        }

        Body.Children.Add(Kit.Box(noticesGrid));

        // 3 & 4. Bottom 2-column balanced row: Refresh interval | System & panel behaviour
        var bottomGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*, 14, *"),
            RowDefinitions = new RowDefinitions("Auto, 8, *")
        };

        var refreshHeading = Kit.Section("Atualização do painel");
        Grid.SetColumn(refreshHeading, 0);
        Grid.SetRow(refreshHeading, 0);

        var systemHeading = Kit.Section("Sistema e painel");
        Grid.SetColumn(systemHeading, 2);
        Grid.SetRow(systemHeading, 0);

        _visibleCombo = CreateIntervalCombo();
        _hiddenCombo = CreateIntervalCombo();
        _visibleCombo.SelectionChanged += (_, _) => OnVisibleIntervalChanged();
        _hiddenCombo.SelectionChanged += (_, _) => OnHiddenIntervalChanged();

        var refreshContent = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Top };
        refreshContent.Children.Add(BuildIntervalRow("Painel aberto", "2 s a 5 min", _visibleCombo));
        refreshContent.Children.Add(BuildIntervalRow("Painel oculto", "10 s a 1 h", _hiddenCombo));
        var refreshBox = Kit.Box(refreshContent);
        refreshBox.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetColumn(refreshBox, 0);
        Grid.SetRow(refreshBox, 2);

        var systemContent = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Top };
        var (autostartRow, autostartCheck) = BuildCheckRow(
            "Iniciar com o sistema",
            _backend.AutostartHint ?? "Abre o QuotaDesk oculto ao iniciar a sessão.",
            _backend.AutostartEnabled,
            OnAutostartChanged);
        _autostartCheck = autostartCheck;
        _autostartCheck.IsEnabled = _backend.AutostartSupported;
        _autostartCheck.Opacity = _backend.AutostartSupported ? 1.0 : 0.55;
        systemContent.Children.Add(autostartRow);

        var closeHint = _backend.IsPopupMode
            ? "No modo flutuante, clicar fora esconde o painel."
            : "No modo flutuante (macOS ou --flutuante), clicar fora esconde o painel. Nesta abertura está em janela comum.";
        var (closeRow, closeCheck) = BuildCheckRow(
            "Fechar ao clicar fora",
            closeHint,
            _backend.Settings.CloseOnClickOutside,
            on => SaveBool(s => s.CloseOnClickOutside = on));
        _closeOutsideCheck = closeCheck;
        systemContent.Children.Add(closeRow);

        var systemBox = Kit.Box(systemContent);
        systemBox.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetColumn(systemBox, 2);
        Grid.SetRow(systemBox, 2);

        bottomGrid.Children.Add(refreshHeading);
        bottomGrid.Children.Add(systemHeading);
        bottomGrid.Children.Add(refreshBox);
        bottomGrid.Children.Add(systemBox);
        Body.Children.Add(bottomGrid);

        // Footer
        Footer.Children.Add(Kit.Button("Fechar", Close, primary: true));

        _backend.ExternalChanged += OnExternalChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            _backend.ExternalChanged -= OnExternalChanged;
            _backend.Detach();
        };

        SyncFromBackend();
        if (!string.IsNullOrWhiteSpace(initialWarning)) ShowWarning(initialWarning, popup: false);
    }

    private void OnExternalChanged()
    {
        // With a click still on its way to the disk the window keeps what was clicked; the last answer brings it up to date.
        if (!_syncing && !_closed && _saving == 0) SyncFromBackend();
    }

    private void SyncFromBackend()
    {
        _syncing = true;
        try
        {
            var s = _backend.Settings;
            _notifyRenewalsCheck.IsChecked = s.NotifyRenewals;
            _notifyPlanChangesCheck.IsChecked = s.NotifyPlanChanges;
            if (_notifyPcAlertsCheck is not null) _notifyPcAlertsCheck.IsChecked = s.NotifyPcAlerts;
            _closeOutsideCheck.IsChecked = s.CloseOnClickOutside;
            if (_pcMonitorCheck is not null) _pcMonitorCheck.IsChecked = s.PcMonitor;
            _autostartCheck.IsEnabled = _backend.AutostartSupported;
            _autostartCheck.Opacity = _backend.AutostartSupported ? 1.0 : 0.55;
            _autostartCheck.IsChecked = _backend.AutostartEnabled;

            (_visibleSeconds, _hiddenSeconds) = _backend.Intervals();
            FillIntervalCombo(_visibleCombo, SettingsRules.VisiblePresets, _visibleSeconds, SettingsRules.DefaultVisibleSeconds, ref _visibleOptions);
            FillIntervalCombo(_hiddenCombo, SettingsRules.HiddenPresets, _hiddenSeconds, SettingsRules.DefaultHiddenSeconds, ref _hiddenOptions);

            RebuildCards();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RebuildCards()
    {
        _cardsList.Children.Clear();
        _cardRows.Clear();

        var entries = _backend.AvailableCards();
        var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var availableIds = entries.Select(e => e.Id).ToList();
        var ordered = SettingsRules.OrderedAvailableCards(availableIds, _backend.Settings.CardOrder);
        var visible = SettingsRules.VisibleCards(availableIds, _backend.Settings.CardOrder, _backend.Settings.HiddenCards);
        var visibleSet = visible.ToHashSet(StringComparer.Ordinal);

        for (var i = 0; i < ordered.Count; i++)
        {
            var id = ordered[i];
            if (!byId.TryGetValue(id, out var entry)) continue;
            var isVisible = visibleSet.Contains(id);
            var isLastVisible = isVisible && visibleSet.Count <= 1;

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto, *, Auto")
            };

            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = Look.Brush(entry.Accent),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 10, 0)
            };
            Grid.SetColumn(dot, 0);

            var check = Kit.Check(entry.DisplayName, isVisible, on => ToggleCardVisibility(id, on));
            check.VerticalAlignment = VerticalAlignment.Center;
            if (isLastVisible) ToolTip.SetTip(check, AIUsageMonitor.CardCatalog.LastOneHint);
            Grid.SetColumn(check, 1);

            var up = CompactButton("Subir", () => ShiftCard(id, -1), minWidth: 66);
            var down = CompactButton("Descer", () => ShiftCard(id, +1), minWidth: 70);
            up.IsEnabled = i > 0;
            down.IsEnabled = i < ordered.Count - 1;

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            actions.Children.Add(up);
            actions.Children.Add(down);
            Grid.SetColumn(actions, 2);

            rowGrid.Children.Add(dot);
            rowGrid.Children.Add(check);
            rowGrid.Children.Add(actions);

            var rowBorder = new Border
            {
                Background = Look.Brush(Look.Raised),
                BorderBrush = Look.Brush(Look.Rgb(46, 50, 56)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 3),
                Child = rowGrid
            };
            _cardsList.Children.Add(rowBorder);
            _cardRows[id] = new CardRowControls(check, up, down);
        }

        _resetCardsButton.IsEnabled = SettingsRules.IsCustomCards(_backend.Settings, availableIds);
    }

    // ---------------------------------------------------------------- handlers

    private bool ToggleCardVisibility(string id, bool show)
    {
        if (_syncing) return true;
        var availableIds = _backend.AvailableCards().Select(e => e.Id).ToList();
        var hide = !show;
        // Pre-validate against current state so a rule refusal never touches disk.
        if (hide && !SettingsRules.CanHide(id, availableIds, _backend.Settings.CardOrder, _backend.Settings.HiddenCards))
        {
            ShowWarning(AIUsageMonitor.CardCatalog.LastOneHint, popup: false);
            return false;
        }

        Save(() =>
        {
            string? refusal = null;
            var saved = _backend.ChangeSettings(s => SettingsRules.TryApplyHidden(s, availableIds, id, hide, out refusal));
            return new Outcome(saved && refusal is null, refusal ?? AIUsageMonitor.CardCatalog.SaveFailedText, Popup: refusal is null);
        }, AIUsageMonitor.CardCatalog.SaveFailedText);
        return true;
    }

    private void ShiftCard(string id, int step)
    {
        if (_syncing) return;
        var availableIds = _backend.AvailableCards().Select(e => e.Id).ToList();
        SaveChange(s => SettingsRules.TryApplyShift(s, availableIds, id, step), AIUsageMonitor.CardCatalog.SaveFailedText);
    }

    private void OnResetCards()
    {
        if (_syncing) return;
        var availableIds = _backend.AvailableCards().Select(e => e.Id).ToList();
        SaveChange(s => SettingsRules.ApplyResetCards(s, availableIds), AIUsageMonitor.CardCatalog.SaveFailedText);
    }

    private bool SavePcMonitor(bool on) => SaveBool(s => s.PcMonitor = on);

    private bool SaveBool(Action<AIUsageMonitor.AppSettings> apply)
    {
        if (!_syncing) SaveChange(apply, SettingsRules.SaveFailedText);
        return true;
    }

    /// <summary>How a saving went. <paramref name="Text"/>: what to say when it did not work.</summary>
    private sealed record Outcome(bool Ok, string Text, bool Popup = true);

    private void SaveChange(Action<AIUsageMonitor.AppSettings> apply, string failure) =>
        Save(() => new Outcome(_backend.ChangeSettings(apply), failure), failure);

    /// <summary>
    /// 01/12/2026: reading and writing settings.json does not hold the window (a home folder on the network can take
    /// seconds). What was clicked stays on screen; when the last saving answers, the window shows what is really saved,
    /// which puts back a click that could not be saved.
    /// </summary>
    private void Save(Func<Outcome> work, string failure, Action? saved = null)
    {
        _saving++;
        _backend.Run(work, new Outcome(false, failure), outcome =>
        {
            _saving--;
            // With the window already closed there is still somebody to tell: what was asked was not saved.
            if (_closed) { if (outcome.Ok) saved?.Invoke(); else _backend.Warn("Configurações", outcome.Text); return; }
            if (outcome.Ok) { saved?.Invoke(); ClearWarning(); }
            else ShowWarning(outcome.Text, outcome.Popup);
            if (_saving == 0) SyncFromBackend();
        });
    }

    private bool OnAutostartChanged(bool on)
    {
        if (_syncing) return true;
        if (!_backend.AutostartSupported)
        {
            ShowWarning("Neste sistema o início automático não é configurado por esta janela.", popup: false);
            return false;
        }
        Save(() =>
        {
            var ok = _backend.SetAutostart(on, out var problem);
            return new Outcome(ok, string.IsNullOrWhiteSpace(problem)
                ? "Não foi possível mudar o início automático."
                : "Não foi possível mudar o início automático: " + problem);
        }, "Não foi possível mudar o início automático.");
        return true;
    }

    private void OnVisibleIntervalChanged()
    {
        if (_syncing) return;
        var index = _visibleCombo.SelectedIndex;
        if (index < 0 || index >= _visibleOptions.Count) return;
        var next = _visibleOptions[index];
        if (next == _visibleSeconds) return;
        _visibleSeconds = next;
        SaveInterval(SettingsRules.VisibleIntervalKey, next);
    }

    private void OnHiddenIntervalChanged()
    {
        if (_syncing) return;
        var index = _hiddenCombo.SelectedIndex;
        if (index < 0 || index >= _hiddenOptions.Count) return;
        var next = _hiddenOptions[index];
        if (next == _hiddenSeconds) return;
        _hiddenSeconds = next;
        SaveInterval(SettingsRules.HiddenIntervalKey, next);
    }

    private void SaveInterval(string key, int seconds) =>
        Save(() => new Outcome(_backend.ChangeSettings(_ => { }, extra => SettingsRules.WriteInterval(extra, key, seconds)), SettingsRules.IntervalSaveFailedText),
            SettingsRules.IntervalSaveFailedText,
            () =>
            {
                var (visible, hidden) = _backend.Intervals();
                _backend.ApplyIntervals(visible, hidden);
            });

    // ---------------------------------------------------------------- UI helpers

    private void ShowWarning(string message, bool popup)
    {
        _warningText.Text = message;
        _warningBox.IsVisible = true;
        if (popup) _backend.Warn("Configurações", message);
    }

    private void ClearWarning()
    {
        _warningText.Text = "";
        _warningBox.IsVisible = false;
    }

    private static (Control Row, CheckBox Box) BuildCheckRow(string text, string hint, bool value, Func<bool, bool> changed)
    {
        var box = Kit.Check(text, value, changed);
        var line = Kit.Hint(hint);
        line.Margin = new Thickness(28, 0, 0, 0);
        var row = new StackPanel { Spacing = 0 };
        row.Children.Add(box);
        row.Children.Add(line);
        return (row, box);
    }

    private static Control BuildIntervalRow(string title, string hint, ComboBox combo)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*, 10, Auto") };
        var left = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Kit.Text(title, 13.5, Look.Ink));
        left.Children.Add(Kit.Hint(hint));
        Grid.SetColumn(left, 0);
        Grid.SetColumn(combo, 2);
        grid.Children.Add(left);
        grid.Children.Add(combo);
        return grid;
    }

    private static ComboBox CreateIntervalCombo()
    {
        var combo = new ComboBox
        {
            Width = 196,
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            FontFamily = Look.Regular.FontFamily,
            FontSize = 12.5,
            Padding = new Thickness(10, 5),
            Background = Look.Brush(Look.Raised),
            BorderBrush = Look.Brush(Look.Edge),
            BorderThickness = new Thickness(1),
            Foreground = Look.Brush(Look.Ink)
        };
        combo.Resources["ComboBoxBackground"] = Look.Brush(Look.Raised);
        combo.Resources["ComboBoxBackgroundPointerOver"] = Look.Brush(Look.Rgb(48, 52, 57));
        combo.Resources["ComboBoxBackgroundPressed"] = Look.Brush(Look.Rgb(33, 36, 40));
        combo.Resources["ComboBoxBorderBrush"] = Look.Brush(Look.Edge);
        combo.Resources["ComboBoxBorderBrushPointerOver"] = Look.Brush(Look.Dim);
        combo.Resources["ComboBoxForeground"] = Look.Brush(Look.Ink);
        combo.Resources["ComboBoxDropDownBackground"] = Look.Brush(Look.Card);
        combo.Resources["ComboBoxDropDownBorderBrush"] = Look.Brush(Look.Edge);
        return combo;
    }

    private static void FillIntervalCombo(ComboBox combo, IReadOnlyList<int> presets, int current, int defaultSeconds, ref IReadOnlyList<int> options)
    {
        var next = SettingsRules.OptionsWithCurrent(presets, current);
        if (!next.SequenceEqual(options) || combo.Items.Count != next.Count)
        {
            options = next;
            combo.Items.Clear();
            foreach (var seconds in next)
                combo.Items.Add(SettingsRules.FormatDuration(seconds, seconds == defaultSeconds));
        }

        var selectedIndex = 0;
        for (var i = 0; i < options.Count; i++)
            if (options[i] == current) { selectedIndex = i; break; }
        if (combo.SelectedIndex != selectedIndex) combo.SelectedIndex = selectedIndex;
    }

    private static Button CompactButton(string text, Action click, double minWidth)
    {
        var button = Kit.Button(text, click);
        button.MinWidth = minWidth;
        button.MinHeight = 28;
        button.FontSize = 12.5;
        button.Padding = new Thickness(10, 3);
        return button;
    }
}

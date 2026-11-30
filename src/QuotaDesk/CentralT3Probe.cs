namespace AIUsageMonitor;

/// <summary>
/// Phase 0 proof window, now a thin frame around <see cref="CentralT3Host"/>, the same control the
/// Central's T3 tab uses: one place for the filters, the watch and the profile. Personal build only ("--t3-probe").
/// </summary>
internal sealed class CentralT3Probe : DarkForm
{
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Label, AutoEllipsis = true };
    private readonly Button _pair = new() { Text = "Tela de pareamento", FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, Cursor = Cursors.Hand, AutoSize = true };
    private readonly CentralT3Host _t3 = new() { Dock = DockStyle.Fill, ShowClassicButton = false };

    public CentralT3Probe() : base("T3 Code · prova")
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1280, 860);
        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 2, Padding = new Padding(10, 4, 10, 4), BackColor = Theme.Skin(Color.FromArgb(14, 17, 26)) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pair.FlatAppearance.BorderColor = Theme.Skin(Color.FromArgb(60, 68, 90));
        top.Controls.Add(_status, 0, 0);
        top.Controls.Add(_pair, 1, 0);
        Controls.Add(_t3);
        Controls.Add(top);
        top.BringToFront();
        _t3.BringToFront();
        Bar.SendToBack();
        _t3.StatusChanged += text => { if (!IsDisposed) _status.Text = text; };
        _pair.Click += (_, _) => _t3.OpenPairing();
        Shown += (_, _) => { _t3.Fit(DeviceDpi / 96f); _t3.Activate(); };
    }
}

using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

internal sealed partial class CentralT3Host
{
    internal CoreWebView2? LiveCore => _ready == _generation ? _view?.CoreWebView2 : null;
}

internal sealed partial class CentralForm
{
    private readonly Dictionary<string, PreviewMonitor> _monitors = new();

    private void AddLiveTools(ContextMenuStrip menu, string id, bool includeDesktop = true)
    {
        menu.Items.Add(AppMenu.Heading(menu, id == T3MacId ? "Conexão do Mac" : "Conexão deste PC"));
        if (includeDesktop)
            menu.Items.Add(AppMenu.Item(menu, "Abrir T3 Desktop…", () =>
            {
                if (!CentralT3Host.StartDesktop())
                    MessageBox.Show(this, "Não foi possível abrir o T3 Desktop. A Central continua disponível.", "T3 Code");
            }, "Abre o cliente oficial. Confira o ambiente selecionado no app."));
        if (includeDesktop && File.Exists(CentralT3Host.FrontendArchive))
            menu.Items.Add(AppMenu.Item(menu, "Preparar interface do T3 0.1.16…", CentralT3Host.PrepareFrontend));
        menu.Items.Add(AppMenu.Item(menu, "Agent Live View…", () =>
        {
            if (!IsAgentVisible(id)) SetAgentVisible(id, true);
            if (FindPage(id) is not { } tab) return;
            Select(tab);
            if (_monitors.Remove(id, out var old)) old.Dispose();
            var live = new PreviewMonitor(this, tab);
            _monitors[id] = live;
            live.Disposed += (_, _) => { if (_monitors.GetValueOrDefault(id) == live) _monitors.Remove(id); };
            live.Show();
        }, "Acompanha a prévia atual do navegador do T3 em uma janela flutuante."));
        if (_monitors.Count > 1)
            menu.Items.Add(AppMenu.Item(menu, "Organizar prévias em mosaico", TilePreviews));
    }

    private bool Watching(string id) => _monitors.TryGetValue(id, out var monitor) &&
        !monitor.IsDisposed && monitor.Visible && FindPage(id) == monitor.Tab;

    private void TilePreviews()
    {
        var area = Screen.FromControl(this).WorkingArea;
        var windows = _monitors.Values.ToArray();
        for (var i = 0; i < windows.Length; i++)
        {
            var window = windows[i];
            window.ExitFullScreen();
            window.WindowState = FormWindowState.Normal;
            bool portrait = area.Height > area.Width;
            int step = (portrait ? area.Height : area.Width) / windows.Length;
            window.Bounds = portrait ? new Rectangle(area.X, area.Y + step * i, area.Width, step)
                : new Rectangle(area.X + step * i, area.Y, step, area.Height);
        }
    }

    private sealed class PreviewMonitor : Form
    {
        internal CentralTab Tab { get; }
        private readonly CentralForm _central;
        private readonly PictureBox _picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
        private readonly ComboBox _label = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };
        private string? _key;
        private Rectangle _restore;
        private FormWindowState _restoreState;
        private readonly FlowLayoutPanel _actions = new() { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true };
        private bool FullScreen => FormBorderStyle == FormBorderStyle.None;

        private void ToggleFullScreen()
        {
            if (FullScreen) { ExitFullScreen(); return; }
            var target = Screen.FromControl(this).Bounds;
            _restoreState = WindowState;
            _restore = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            _actions.Visible = _label.Visible = false;
            Bounds = target;
        }

        internal void ExitFullScreen()
        {
            if (!FullScreen) return;
            FormBorderStyle = FormBorderStyle.Sizable;
            _actions.Visible = _label.Visible = true;
            Bounds = _restore;
            WindowState = _restoreState;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F11) { ToggleFullScreen(); return true; }
            if (keyData == Keys.Escape && FullScreen) { ExitFullScreen(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ActionButton(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Color.White };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(49,61,80);
            b.Click += (_, _) => action();
            _actions.Controls.Add(b);
        }
        private static readonly string Script = ReadScript();

        private static string ReadScript()
        {
            using var stream = typeof(CentralForm).Assembly.GetManifestResourceStream("t3.live-view.js")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        internal PreviewMonitor(CentralForm central, CentralTab tab)
        {
            _central = central;
            Tab = tab;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(680, 440);
            MinimumSize = new Size(360, 240);
            BackColor = Color.FromArgb(20, 24, 32);
            _label.Items.AddRange(["Automático · agente ou sessão do T3", "Codex", "Claude Code", "Antigravity · Neon"]);
            _label.SelectedIndex = 0;
            _picture.DoubleClick += (_, _) => ToggleFullScreen();
            ActionButton("Tela cheia · F11", ToggleFullScreen);
            ActionButton("Voltar ao chat", () =>
            {
                if (_central.IsDisposed || _central.FindPage(Tab.Id) != Tab) return;
                _central.Show();
                if (_central.WindowState == FormWindowState.Minimized) _central.WindowState = FormWindowState.Normal;
                _central.Select(Tab);
                _central.Activate();
                Close();
            });
            ActionButton("Mosaico", () => { if (_central._monitors.Count > 1) _central.TilePreviews();
                else MessageBox.Show(this, "Abra o Live View em outra aba do T3 para organizar as duas prévias.", "Mosaico"); });
            Controls.AddRange([_picture, _label, _actions]);
            _timer.Tick += TickAsync;
            UpdateFrame(null);
            _timer.Start();
        }

        private void UpdateFrame(Bitmap? image)
        {
            var old = _picture.Image;
            _picture.Image = image;
            old?.Dispose();
            Text = "Live View · " + (Tab.Id == T3MacId ? "Conexão Mac" : "Conexão local")
                + (image == null ? " · Aguardando prévia do navegador T3" : "");
        }

        private CoreWebView2? Trusted(out string origin)
        {
            origin = "";
            if (_central.IsDisposed || _central.FindPage(Tab.Id) != Tab) return null;
            bool mac = Tab.Id == T3MacId;
            var address = mac ? _central.T3MacUrl : _central._t3Host?.Origin?.AbsoluteUri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || (mac ? CentralT3Policy.EnvironmentHostOf(address) == null : !uri.IsLoopback)) return null;
            origin = uri.GetLeftPart(UriPartial.Authority);
            var core = mac ? Tab.View?.CoreWebView2 : _central._t3Host?.LiveCore;
            return Uri.TryCreate(core?.Source, UriKind.Absolute, out var source)
                && source.GetLeftPart(UriPartial.Authority) == origin ? core : null;
        }

        private async void TickAsync(object? sender, EventArgs args)
        {
            _timer.Stop();
            Bitmap? next = null;
            try
            {
                if (_central.IsDisposed || _central.FindPage(Tab.Id) != Tab) { Close(); return; }
                if (WindowState == FormWindowState.Minimized || Trusted(out var origin) is not { } core) return;
                var js = $"({Script})({JsonSerializer.Serialize(origin)},{JsonSerializer.Serialize(_key)},{JsonSerializer.Serialize(_label.SelectedIndex > 0 ? _label.Text : string.Empty)},{(FullScreen ? 1600 : 960)})";
                var result = await core.ExecuteScriptAsync(js);
                if (IsDisposed || result.Length > 3000000 || Trusted(out var current) != core || current != origin) return;
                using var doc = JsonDocument.Parse(result);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                var key = doc.RootElement.GetProperty("key").GetString();
                var data = doc.RootElement.GetProperty("frame").GetString();
                const string prefix = "data:image/jpeg;base64,";
                if (key == null || key.Length > 4096 || (_key != null && key != _key)
                    || data == null || !data.StartsWith(prefix, StringComparison.Ordinal)) return;
                using var bytes = new MemoryStream(Convert.FromBase64String(data[prefix.Length..]));
                using var image = Image.FromStream(bytes, false, true);
                if (image.Width > 1600 || image.Height > 1000) return;
                next = new Bitmap(image);
                _key = key;
            }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException
                or JsonException or FormatException or KeyNotFoundException or OperationCanceledException) { }
            finally
            {
                if (!IsDisposed)
                {
                    UpdateFrame(next);
                    _timer.Interval = next == null ? 1200 : 300;
                    _timer.Start();
                }
                else next?.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed) { _timer.Dispose(); _picture.Image?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

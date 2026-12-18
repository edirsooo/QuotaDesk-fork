using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

internal sealed record PublicRelease(string Tag, string Digest)
{
    internal const string Current = "v20261218-1404";
    private const string Repo = "edirsooo/QuotaDesk-fork";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };
    internal static bool Installed => string.Equals(Environment.ProcessPath, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "QuotaDesk", "QuotaDesk.exe"),
        StringComparison.OrdinalIgnoreCase);

    internal static PublicRelease? Parse(JsonElement release)
    {
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        if (tag is null || !DateTime.TryParseExact(tag, "'v'yyyyMMdd-HHmm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _)) throw new InvalidDataException();
        if (string.CompareOrdinal(tag, Current) <= 0) return null;
        var name = $"QuotaDesk-{tag[1..]}.zip";
        var asset = release.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("name").GetString() == name);
        var hash = asset.GetProperty("digest").GetString();
        if (asset.GetProperty("browser_download_url").GetString() != $"https://github.com/{Repo}/releases/download/{tag}/{name}"
            || hash is null || !Regex.IsMatch(hash, @"\Asha256:[a-f0-9]{64}\z")) throw new InvalidDataException();
        return new(tag, hash);
    }

    private static bool checking;
    internal static async Task Check(Action<PublicRelease>? notify = null)
    {
        if (checking) return;
        checking = true;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            request.Headers.UserAgent.ParseAdd("QuotaDesk");
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            var update = Parse(json.RootElement);
            if (notify != null) { if (update != null) notify(update); return; }
            if (update == null) MessageBox.Show($"Você já usa a versão mais recente ({Current}).", "QuotaDesk");
            else update.Offer();
        }
        catch (Exception)
        {
            if (notify == null) MessageBox.Show("Não foi possível confirmar a versão no GitHub. Tente novamente mais tarde.", "QuotaDesk");
        }
        finally { checking = false; }
    }

    private static bool running;
    internal async void Offer()
    {
        if (running || !Installed) return;
        running = true;
        try
        {
            if (MessageBox.Show($"Atualizar de {Current} para {Tag}?\n\nSalve seus rascunhos antes de continuar. O QuotaDesk vai baixar o pacote do GitHub, conferir a integridade e reiniciar. Suas preferências serão mantidas.",
                "QuotaDesk · Atualização disponível", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var folder = Directory.CreateTempSubdirectory("QuotaDesk-update-").FullName;
            var file = Path.Combine(folder, "ATUALIZAR.ps1");
            using (var script = typeof(PublicRelease).Assembly.GetManifestResourceStream("public.update")!)
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                script.CopyTo(output);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
                { UseShellExecute = false, WorkingDirectory = folder };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file, "-ExpectedTag", Tag, "-ExpectedDigest", Digest })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException();
        }
        catch (Exception)
        {
            MessageBox.Show("A atualização não foi concluída. Confira sua conexão ou use ATUALIZAR.bat na pasta extraída.", "QuotaDesk");
        }
        finally { running = false; }
    }
}

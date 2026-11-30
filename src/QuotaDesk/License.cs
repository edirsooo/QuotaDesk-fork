#if PRO || SALE
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace AIUsageMonitor;

/// <summary>
/// Supporter subscription licence (Hotmart monthly recurring + Supabase Edge Function).
/// Unlike the old full-app gate, the Monitor is always free: only the Central, Mesa and Arsenal call EnsurePro().
/// The server signs ECDSA P-256 passes ({ t, m, e, g, x, p, s }) checked locally against the embedded public key.
/// </summary>
internal static class License
{
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEFDJPcEf08KNzZBFvVCpkhea9H0ZL+H/siDE5u68U3JccbqRl4GY17OQLHu74tPi34oTlKdlOxaHDAXgB5TGM4Q==";
    private static readonly TimeSpan InWarranty = TimeSpan.FromHours(26), AfterWarranty = TimeSpan.FromDays(30);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static System.Threading.Timer? _watch;
    private static int _watchBusy;

    internal enum State { Ok, Stale, Expired, Revoked, Invalid }

    internal sealed record Pass(
        string Transaction,
        string Machine,
        DateTimeOffset Issued,
        DateTimeOffset Warranty,
        DateTimeOffset? CycleUntil,
        string Plan,
        bool Revoked);

    /// <summary>Fires if a background check sees that the subscription was refunded or expired.</summary>
    public static event Action<string>? Revoked;

    private static string Url =>
        typeof(License).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "LicencaUrl")?.Value ?? "";

    private static string Store => Path.Combine(ClaudeIntegration.DataDirectory, "licenca.json");

    /// <summary>This computer and this Windows user, as an opaque 16-byte hash.</summary>
    internal static string Machine
    {
        get
        {
            string guid;
            try
            {
                using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                guid = key?.GetValue("MachineGuid") as string ?? Environment.MachineName;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { guid = Environment.MachineName; }
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes("QuotaDesk|" + guid + "|" + Environment.UserName));
            return Convert.ToHexString(hash, 0, 16);
        }
    }

    internal static Pass? Read(string? token)
    {
        try
        {
            var parts = (token ?? "").Split('.');
            if (parts.Length != 2) return null;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
            if (!key.VerifyData(Encoding.ASCII.GetBytes(parts[0]), Unbase64(parts[1]), HashAlgorithmName.SHA256)) return null;
            using var doc = JsonDocument.Parse(Unbase64(parts[0]));
            var root = doc.RootElement;
            DateTimeOffset? cycle = root.TryGetProperty("x", out var xProp) && xProp.TryGetInt64(out var xs) && xs > 0
                ? DateTimeOffset.FromUnixTimeSeconds(xs) : null;
            var plan = root.TryGetProperty("p", out var pProp) ? pProp.GetString() ?? "apoiador" : "apoiador";
            return new Pass(
                root.GetProperty("t").GetString()!,
                root.GetProperty("m").GetString()!,
                DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("e").GetInt64()),
                DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("g").GetInt64()),
                cycle,
                plan,
                root.GetProperty("s").GetString() != "ok");
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    internal static State Judge(Pass? pass, string machine, DateTimeOffset now)
    {
        if (pass is null || pass.Machine != machine) return State.Invalid;
        if (pass.Revoked) return State.Revoked;
        if (pass.Issued > now + TimeSpan.FromHours(26)) return State.Stale;
        if (pass.CycleUntil is { } until && now > until) return State.Expired;
        return now - pass.Issued <= (now < pass.Warranty ? InWarranty : AfterWarranty) ? State.Ok : State.Stale;
    }

    private static byte[] Unbase64(string text)
    {
        text = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
    }

    private static (string Email, string Transaction, string Token)? Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Store));
            var root = doc.RootElement;
            return (
                root.GetProperty("email").GetString() ?? "",
                root.GetProperty("transacao").GetString() ?? "",
                root.GetProperty("passe").GetString() ?? "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static void Save(string email, string transaction, string token)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
            var temp = Store + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["email"] = email,
                ["transacao"] = transaction,
                ["passe"] = token,
            }));
            File.Move(temp, Store, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static async Task<(string? Token, string? Error)> AskAsync(string action, string email, string transaction)
    {
        if (Url.Length == 0) return (null, "rede");
        try
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["acao"] = action,
                ["email"] = email,
                ["transacao"] = transaction,
                ["maquina"] = Machine,
                ["nome"] = Environment.MachineName,
            });
            using var answer = await Http.PostAsync(Url, new StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(await answer.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("passe", out var pass)) return (pass.GetString(), null);
            return (null, doc.RootElement.TryGetProperty("erro", out var error) ? error.GetString() ?? "servidor" : "servidor");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { return (null, "rede"); }
    }

    /// <summary>Downloads the updated Arsenal catalog from Supabase for an active supporter machine.</summary>
    internal static async Task<(string? Json, string? Error)> FetchArsenalAsync()
    {
        if (Url.Length == 0) return (null, "Servidor de sincronização não configurado nesta compilação.");
        if (Load() is not { } s || s.Transaction.Length == 0) return (null, "Ative sua assinatura de apoiador para sincronizar o Arsenal.");
        try
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["acao"] = "arsenal",
                ["transacao"] = s.Transaction,
                ["maquina"] = Machine,
            });
            using var answer = await Http.PostAsync(Url, new StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false);
            var raw = await answer.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("itens", out _)) return (raw, null);
            var err = doc.RootElement.TryGetProperty("erro", out var e) ? e.GetString() : "servidor";
            return (null, Explain(err));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return (null, Explain("rede"));
        }
    }

    internal static string Explain(string? error) => error switch
    {
        "nao_encontrada" => "Não achei essa assinatura. Confira o e-mail e o código HP… ou da assinatura.",
        "cancelada" => "Essa assinatura foi cancelada ou reembolsada.",
        "expirada" => "O ciclo desta assinatura venceu. Renove na Hotmart para reativar a Central.",
        "limite" => "Essa assinatura já está ativa em 2 computadores.",
        "maquina" => "Este computador ainda não foi ativado com essa assinatura.",
        "rede" => "Sem resposta do servidor. Confira a internet e tente de novo.",
        _ => "O servidor não conseguiu responder agora. Tente de novo em instantes.",
    };

    /// <summary>Short human summary for Settings → Central / status badge.</summary>
    public static string StatusSummary()
    {
        if (Load() is not { } s || Read(s.Token) is not { } p) return "Plano gratuito (Monitor livre · Central bloqueada)";
        var st = Judge(p, Machine, DateTimeOffset.UtcNow);
        if (st != State.Ok) return "Assinatura inativa ou vencida";
        return p.CycleUntil is { } until
            ? $"Apoiador ativo ({s.Email}) · ciclo até {until.ToLocalTime():dd/MM/yyyy}"
            : $"Apoiador ativo ({s.Email})";
    }

    /// <summary>Opens the supporter dialog from Settings → Central even when a subscription is already active.</summary>
    public static void ShowManageDialog(IWin32Window? owner = null)
    {
        var saved = Load();
        using var form = new SupporterDialog(
            withActivation: true,
            initialEmail: saved?.Email ?? "",
            statusNote: StatusSummary(),
            onActivate: async (email, tx) =>
            {
                var (token, error) = await AskAsync("ativar", email, tx);
                if (Judge(Read(token), Machine, DateTimeOffset.UtcNow) == State.Ok) return (token, null);
                return (null, Explain(error ?? "servidor"));
            });
        if (form.ShowDialog(owner) == DialogResult.OK)
        {
            Save(form.Email, form.Transaction, form.Token);
            Watch(TimeSpan.FromHours(4));
        }
    }

    /// <summary>
    /// Gate called ONLY when opening the Central (or Arsenal). Never blocks the free Monitor or the UI thread.
    /// </summary>
    public static async Task<bool> EnsureProAsync(IWin32Window? owner = null)
    {
        var saved = Load();
        string? note = null;
        if (saved is { } s && s.Transaction.Length > 0)
        {
            var state = Judge(Read(s.Token), Machine, DateTimeOffset.UtcNow);
            if (state == State.Ok) { Watch(TimeSpan.FromSeconds(20)); return true; }
            if (state != State.Revoked)
            {
                var (token, error) = await AskAsync("conferir", s.Email, s.Transaction);
                var fresh = Judge(Read(token), Machine, DateTimeOffset.UtcNow);
                if (fresh == State.Ok) { Save(s.Email, s.Transaction, token!); Watch(TimeSpan.FromHours(4)); return true; }
                if (fresh == State.Revoked) { Save(s.Email, s.Transaction, token!); state = State.Revoked; }
                else if (fresh == State.Expired) { Save(s.Email, s.Transaction, token!); note = Explain("expirada"); }
                else if (error == "rede") note = Explain("rede");
            }
            if (state == State.Revoked) note = Explain("cancelada");
        }

        using var form = new SupporterDialog(
            withActivation: true,
            initialEmail: saved?.Email ?? "",
            statusNote: note,
            onActivate: async (email, tx) =>
            {
                var (token, error) = await AskAsync("ativar", email, tx);
                if (Judge(Read(token), Machine, DateTimeOffset.UtcNow) == State.Ok) return (token, null);
                return (null, Explain(error ?? "servidor"));
            });
        if (form.ShowDialog(owner) != DialogResult.OK) return false;
        Save(form.Email, form.Transaction, form.Token);
        Watch(TimeSpan.FromHours(4));
        return true;
    }

    public static bool EnsurePro(IWin32Window? owner = null) => EnsureProAsync(owner).GetAwaiter().GetResult();

    /// <summary>Background revalidation while Central is unlocked; if revoked/expired, notifies to close ONLY Central.</summary>
    private static void Watch(TimeSpan first)
    {
        _watch?.Dispose();
        _watch = new System.Threading.Timer(_ =>
        {
            if (Interlocked.Exchange(ref _watchBusy, 1) == 1) return;
            _ = RevalidateWatchAsync();
        }, null, first, TimeSpan.FromHours(4));
    }

    private static async Task RevalidateWatchAsync()
    {
        try
        {
            if (Load() is not { } s) return;
            var (token, _) = await AskAsync("conferir", s.Email, s.Transaction).ConfigureAwait(false);
            var state = Judge(Read(token), Machine, DateTimeOffset.UtcNow);
            if (state == State.Ok) { Save(s.Email, s.Transaction, token!); return; }
            if (state == State.Revoked)
            {
                Save(s.Email, s.Transaction, token!);
                Revoked?.Invoke("Sua assinatura foi cancelada ou reembolsada. A Central será fechada; o Monitor gratuito continua ativo.");
                return;
            }
            if (Judge(Read(s.Token), Machine, DateTimeOffset.UtcNow) is State.Expired or State.Stale)
            {
                Revoked?.Invoke("O ciclo da sua assinatura expirou ou não pôde ser conferido. A Central será fechada; o Monitor gratuito continua ativo.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Licença: conferência", ex); }
        finally { Volatile.Write(ref _watchBusy, 0); }
    }
}
#endif

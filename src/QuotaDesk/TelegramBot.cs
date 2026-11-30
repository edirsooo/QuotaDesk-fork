using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The phone summary: the user's own Telegram bot (created in @BotFather) receives the alerts, the routine's
/// reminders and a daily summary, and answers /resumo, /cotas, /creditos, /pc, /rotina and /link. Only the chat that paired
/// with it is ever answered. WhatsApp has no free API for this, so it is not offered.
/// </summary>
internal sealed class TelegramBot : IDisposable
{
    private const string StoreId = "telegram";
    private readonly AppSettings _settings;
    private readonly Func<string?> _phoneLink;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(70) };
    private readonly CancellationTokenSource _stop = new();
    private DateTimeOffset _pairingUntil;
    private long _offset;
    private string? _loopToken;   // the bot the offset belongs to
    private string _status = "Desligado.";
    private string? _sendProblem;
    /// <summary>The connection and, when the last message was not accepted, why.</summary>
    public string Status => _sendProblem is { } why ? $"{_status} A última mensagem não saiu: {why}." : _status;
    public event Action? Paired;

    public TelegramBot(AppSettings settings, Func<string?> phoneLink)
    {
        _settings = settings;
        _phoneLink = phoneLink;
    }

    private static string Root => ClaudeIntegration.DataDirectory;
    public static bool HasToken => ApiKeyStore.Has(Root, StoreId);
    public static void ForgetToken() => ApiKeyStore.Remove(Root, StoreId);

    /// <summary>Checks the token with the bot API and keeps it (protected by Windows) when it works. Returns the bot's @name.</summary>
    public async Task<string> SaveTokenAsync(string token, CancellationToken ct)
    {
        token = token.Trim();
        if (token.Length < 30 || !token.Contains(':') || token.Any(char.IsWhiteSpace)) throw new InvalidOperationException("Esse não parece o token do BotFather (formato 123456:ABC...).");
        using var doc = JsonDocument.Parse(await _http.GetStringAsync($"https://api.telegram.org/bot{token}/getMe", ct));
        if (!doc.RootElement.GetProperty("ok").GetBoolean()) throw new InvalidOperationException("O Telegram recusou o token.");
        ApiKeyStore.Save(Root, StoreId, token);
        _pairingUntil = DateTimeOffset.Now.AddMinutes(10);
        return "@" + doc.RootElement.GetProperty("result").GetProperty("username").GetString();
    }

    /// <summary>The next message sent to the bot (within 10 minutes) pairs that chat.</summary>
    public void StartPairing() => _pairingUntil = DateTimeOffset.Now.AddMinutes(10);

    public void Start() => _ = LoopAsync();

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (!_settings.TelegramEnabled || ApiKeyStore.Load(Root, StoreId) is not { } token)
                {
                    _status = _settings.TelegramEnabled ? "Sem token: cole o token do BotFather." : "Desligado.";
                    await Task.Delay(TimeSpan.FromSeconds(20), _stop.Token);
                    continue;
                }
                // Another bot: its updates are counted from zero, and what the old one still had is not answered by it.
                if (_loopToken != token) { (_loopToken, _offset, _sendProblem) = (token, 0, null); }
                var json = await _http.GetStringAsync($"https://api.telegram.org/bot{token}/getUpdates?timeout=50&offset={_offset}&allowed_updates=%5B%22message%22%5D", _stop.Token);
                if (ApiKeyStore.Load(Root, StoreId) != token) continue;   // changed during the long wait
                using var doc = JsonDocument.Parse(json);
                _status = _settings.TelegramChat is null ? "Bot conectado: mande qualquer mensagem para ele no Telegram para parear." : "Conectado ao seu chat.";
                foreach (var update in doc.RootElement.GetProperty("result").EnumerateArray())
                {
                    if (ApiKeyStore.Load(Root, StoreId) != token) break;
                    _offset = update.GetProperty("update_id").GetInt64() + 1;
                    if (!update.TryGetProperty("message", out var msg) || !msg.TryGetProperty("chat", out var chat)) continue;
                    var chatId = chat.GetProperty("id").GetInt64();
                    var text = msg.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    if (_settings.TelegramChat is null && DateTimeOffset.Now < _pairingUntil)
                    {
                        _settings.TelegramChat = chatId;
                        _settings.Save();
                        _pairingUntil = default;
                        await TrySendAsync("✅ QuotaDesk conectado! Você vai receber aqui os avisos, os lembretes da Rotina e o resumo do dia.\n\n" + Help(), _stop.Token);
                        Paired?.Invoke();
                        continue;
                    }
                    if (chatId != _settings.TelegramChat) continue;   // somebody else found the bot: no answer at all
                    await TrySendAsync(Answer(text), _stop.Token);
                }
                CheckDailySummary();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                _status = "Sem contato com o Telegram agora; tento de novo em 1 minuto.";
                try { await Task.Delay(TimeSpan.FromMinutes(1), _stop.Token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private string Help() => _phoneLink() is not null
        ? "Comandos: /resumo · /cotas · /creditos · /pc · /rotina · /link (página com os personagens no Wi-Fi de casa)"
        : "Comandos: /resumo · /cotas · /creditos · /pc · /rotina";

    private string Answer(string text)
    {
        var now = DateTimeOffset.Now;
        var cmd = text.Trim().TrimStart('/').Split(' ', '@')[0].ToLowerInvariant();
        var summary = QuotaBoard.Summary(now).Split('\n');
        return cmd switch
        {
            "resumo" or "start" or "status" or "" => "📊 QuotaDesk agora\n\n" + string.Join("\n", summary),
            "cotas" => string.Join("\n", summary.Where(l => !l.StartsWith("🎨") && !l.StartsWith("💻") && !l.StartsWith("🎬") && !l.StartsWith("📝"))),
            "creditos" or "créditos" => string.Join("\n", summary.Where(l => l.StartsWith("🎨"))) is { Length: > 0 } c ? c : "Sem leitura de créditos.",
            "pc" => string.Join("\n", summary.Where(l => l.StartsWith("💻") || l.StartsWith("🎬"))) is { Length: > 0 } p ? p : "Monitor do PC desligado.",
            "rotina" => QuotaBoard.Todo.Count == 0 ? "Nada pendente na rotina de hoje." : "📝 Hoje\n" + string.Join("\n", QuotaBoard.Todo.Select(t => "• " + t)),
            "link" => _phoneLink() is { } link ? $"No Wi-Fi de casa, abra:\n{link}\n\nNo navegador: menu → Adicionar à tela inicial." : "A página do celular foi removida do QuotaDesk; os avisos e o resumo continuam por aqui.",
            _ => Help()
        };
    }

    private void CheckDailySummary()
    {
        var hour = _settings.TelegramSummaryHour;
        if (hour is < 0 or > 23 || _settings.TelegramChat is null) return;
        var now = DateTime.Now;
        var today = now.ToString("yyyy-MM-dd");
        if (now.Hour < hour || _settings.TelegramSummaryDay == today) return;
        if (_summarySending || Environment.TickCount64 < _summaryRetryAt) return;
        _ = SendSummaryAsync(today);
    }

    private bool _summarySending;
    private long _summaryRetryAt;

    /// <summary>The day is marked only after Telegram accepted the summary; refused, it is tried again in 5 minutes.</summary>
    private async Task SendSummaryAsync(string today)
    {
        _summarySending = true;
        try
        {
            if (!await TrySendAsync("☀️ Resumo do dia\n\n" + QuotaBoard.Summary(DateTimeOffset.Now), _stop.Token))
            {
                _summaryRetryAt = Environment.TickCount64 + 5 * 60_000;
                return;
            }
            _settings.TelegramSummaryDay = today;
            _settings.Save();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        finally { _summarySending = false; }
    }

    /// <summary>Fire and forget: alerts never wait for the network.</summary>
    public void Send(string text)
    {
        if (!_settings.TelegramEnabled || _settings.TelegramChat is null) return;
        _ = Task.Run(async () =>
        {
            try { await TrySendAsync(text, _stop.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        });
    }

    /// <summary>Sends and, whatever goes wrong, keeps the reason for <see cref="Status"/> instead of stopping the caller.</summary>
    private async Task<bool> TrySendAsync(string text, CancellationToken ct)
    {
        try { return await SendAsync(text, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { _sendProblem = "sem contato com o Telegram"; }
        catch (System.Security.Cryptography.CryptographicException) { _sendProblem = "o token guardado não pôde ser lido"; }
        return false;
    }

    /// <summary>True when Telegram accepted the message. "Too many requests" is waited for and tried once more.</summary>
    public async Task<bool> SendAsync(string text, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (_settings.TelegramChat is not { } chat || ApiKeyStore.Load(Root, StoreId) is not { } token) return false;
            var (status, answer) = await PostAsync(chat, token, text, ct);
            if (status is >= 200 and < 300) { _sendProblem = null; return true; }
            var (why, wait) = SendProblem(status, answer);
            _sendProblem = why;
            if (attempt > 0 || wait is not { } pause || pause > TimeSpan.FromSeconds(60)) return false;
            await Task.Delay(pause, ct);
        }
    }

    /// <summary>What a refusal means, and how long Telegram asked to wait. Only its code is used: the answer is never shown.</summary>
    internal static (string Why, TimeSpan? Wait) SendProblem(int status, string answer)
    {
        if (status != 429)
            return (status switch
            {
                401 or 404 => "o Telegram não aceita mais este token",
                403 => "o bot foi bloqueado ou a conversa foi apagada",
                400 => "o Telegram recusou a conversa ou o texto",
                _ => $"o Telegram respondeu {status}"
            }, null);
        var seconds = 5;
        try
        {
            using var doc = JsonDocument.Parse(answer);
            if (doc.RootElement.TryGetProperty("parameters", out var p) && p.TryGetProperty("retry_after", out var r) && r.TryGetInt32(out var s)) seconds = Math.Max(1, s);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return ("mensagens demais em pouco tempo", TimeSpan.FromSeconds(seconds));
    }

    private async Task<(int Status, string Answer)> PostAsync(long chat, string token, string text, CancellationToken ct)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["chat_id"] = chat.ToString(), ["text"] = text.Length > 4000 ? text[..4000] : text, ["disable_web_page_preview"] = "true"
        });
        using var answer = await _http.PostAsync($"https://api.telegram.org/bot{token}/sendMessage", body, ct);
        return ((int)answer.StatusCode, answer.IsSuccessStatusCode ? "" : await answer.Content.ReadAsStringAsync(ct));
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http.Dispose();
        _stop.Dispose();
    }
}

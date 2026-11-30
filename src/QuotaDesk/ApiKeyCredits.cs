using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// An API key the user pastes for a service whose official API reports the subscription balance (ElevenLabs).
/// Kept protected by DPAPI for the current Windows user; only the balance endpoint is ever called with it.
/// </summary>
internal static class ApiKeyStore
{
    private static string PathFor(string root, string id) => Path.Combine(root, id + "-apikey.bin");
    private static byte[] Entropy(string id) => SHA256.HashData(Encoding.UTF8.GetBytes("QuotaDesk.ApiKey." + id + ".v1"));

    public static bool Has(string root, string id) => File.Exists(PathFor(root, id));

    public static void Save(string root, string id, string key)
    {
        var bytes = Encoding.UTF8.GetBytes(key.Trim());
        byte[] protectedBytes;
        try { protectedBytes = ProtectedData.Protect(bytes, Entropy(id), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        var path = PathFor(root, id);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllBytes(path + ".tmp", protectedBytes);
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new CreditConnectionException("Não foi possível salvar a chave protegida no Windows."); }
    }

    public static string? Load(string root, string id)
    {
        try
        {
            var path = PathFor(root, id);
            if (!File.Exists(path) || new FileInfo(path).Length > 8192) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy(id), DataProtectionScope.CurrentUser);
            try { var key = Encoding.UTF8.GetString(bytes); return key.Length > 0 ? key : null; }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    /// <summary>False when the saved key is still there (file in use, no permission): the caller must say so.</summary>
    public static bool Remove(string root, string id)
    {
        try { SavedFile.Remove(PathFor(root, id)); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>
/// Removes a saved file without asking File.Exists first: Exists returns false on access errors,
/// which used to hide a failed removal behind a success message. A missing file or folder counts as removed;
/// any other access or I/O error is thrown to the caller.
/// </summary>
internal static class SavedFile
{
    public static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }
}

/// <summary>ElevenLabs' subscription endpoint: credits used this cycle, the cycle's limit and the next reset.</summary>
internal static class ElevenLabsApi
{
    public static readonly Uri Endpoint = new("https://api.elevenlabs.io/v1/user/subscription");
    public const string KeysPage = "https://elevenlabs.io/app/settings/api-keys";

    public static async Task<CreditBalanceFacts> ReadAsync(HttpClient http, string key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Add("xi-api-key", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new CreditConnectionException("O ElevenLabs recusou a chave. Crie uma chave com a permissão \"User → Read\" e cole de novo.");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"ElevenLabs respondeu {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentLength is > 200_000) throw new InvalidDataException("Resposta grande demais.");
        return Parse(await response.Content.ReadAsStringAsync(token));
    }

    /// <summary>{"tier":"creator","character_count":12000,"character_limit":100000,"next_character_count_reset_unix":1767225600}</summary>
    public static CreditBalanceFacts Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        static double? Number(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) && n >= 0 ? n : null;
        if (root.ValueKind != JsonValueKind.Object || Number(root, "character_count") is not { } used || Number(root, "character_limit") is not { } limit)
            throw new InvalidDataException("O ElevenLabs não informou os créditos da assinatura.");
        DateTimeOffset? reset = Number(root, "next_character_count_reset_unix") is { } unix and > 0 and < 4_102_444_800
            ? DateTimeOffset.FromUnixTimeSeconds((long)unix) : null;
        var plan = root.TryGetProperty("tier", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        // Credits reset monthly, also on yearly plans: the cycle is the month before the next reset.
        return new CreditBalanceFacts(Math.Max(0, limit - used), limit > 0 ? limit : null, used, plan, false, reset?.AddMonths(-1), reset)
            { CycleSource = "API do ElevenLabs" };
    }
}

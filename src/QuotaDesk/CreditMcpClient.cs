using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Dedicated, read-only MCP client. Authorizes QuotaDesk itself in the system browser; never reads
/// another application's credentials. Only the exact balance tool names below can be called.
/// </summary>
internal sealed class CreditMcpClient : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const string ProtocolVersion = "2025-06-18";
    private readonly string _providerId;
    private readonly Uri _endpoint;
    private readonly string[] _authHosts;
    private readonly string[] _balanceTools;
    // Read-only history tools. Higgsfield's lists spend/refund/grant entries; its "Subscription Credits" grants
    // give the plan allowance and cycle start. Magnific publishes no history ("No history" in account_balance).
    private string[] _historyTools => _providerId == "higgsfield" ? ["transactions"] : [];
    private string? _historyTool;
    private readonly string _tokenPath;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private TokenState? _credentials;
    private string? _sessionId, _balanceTool;
    private string _protocolVersion = ProtocolVersion;
    private bool _initialized, _disposed;
    private long _requestId;

    public CreditMcpClient(string providerId, string? storageRoot = null)
        : this(providerId, storageRoot, new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })) { }

    // Injectable transport is used only by deterministic local checks. Production uses the official URLs.
    internal CreditMcpClient(string providerId, string? storageRoot, HttpClient http)
    {
        _providerId = providerId.Trim().ToLowerInvariant();
        (_endpoint, _authHosts, _balanceTools) = _providerId switch
        {
            "magnific" => (new Uri("https://mcp.magnific.com"), new[] { "auth.magnific.com", "mcp.magnific.com" }, new[] { "account_balance", "account.balance" }),
            "higgsfield" => (new Uri("https://mcp.higgsfield.ai/mcp"), new[] { "clerk.higgsfield.ai", "mcp.higgsfield.ai" }, new[] { "balance" }),
            _ => throw new ArgumentException("Serviço de créditos desconhecido.", nameof(providerId))
        };
        _http = http;
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _tokenPath = Path.Combine(storageRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageMonitor"), _providerId + "-oauth.bin");
        _credentials = LoadCredentials();
    }

    public bool IsConnected => _credentials is { } state &&
        (state.ExpiresAt > DateTimeOffset.UtcNow || !string.IsNullOrWhiteSpace(state.RefreshToken));

    /// <summary>Explicit user action only. Opens the browser and waits at most three minutes.</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = OperationTimeout(cancellationToken, TimeSpan.FromMinutes(3));
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        // The step is part of every error message, so a failed connection says where it stopped (never what was sent).
        var stage = "descoberta OAuth";
        try
        {
            ThrowIfDisposed();
            var metadata = await DiscoverAsync(timeout.Token).ConfigureAwait(false);
            try { await AuthorizeAsync(metadata, s => stage = s, timeout.Token).ConfigureAwait(false); }
            catch (McpUnauthorizedException) when (stage == "inicialização MCP" && metadata.Scopes.Contains("offline_access", StringComparison.Ordinal))
            {
                // The browser already holds the login, so this second pass normally returns without asking again.
                InvalidateAuthorization();
                stage = "registro do cliente";
                await AuthorizeAsync(metadata with { Scopes = string.Join(' ', metadata.Scopes.Split(' ').Where(s => s != "offline_access")) },
                    s => stage = s, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        { throw Step(stage, stage == "autorização no navegador" ? "o login no navegador não foi concluído em 3 minutos." : "o serviço não respondeu a tempo."); }
        catch (CreditConnectionException ex) { throw Step(stage, ex.Message); }
        catch (HttpRequestException) { throw Step(stage, "não foi possível acessar o serviço. Verifique a internet."); }
        catch (JsonException) { throw Step(stage, "o serviço retornou uma resposta em formato inesperado."); }
        catch (McpUnauthorizedException)
        {
            var diagnosis = stage == "troca de tokens" ? (_lastOAuthError is { } e ? $" ({e})." : ".") : TokenDiagnosis();
            InvalidateAuthorization();
            throw Step(stage, stage == "troca de tokens" ? "o serviço recusou o código de autorização" + diagnosis : "o serviço não aceitou a autorização recém-concedida" + diagnosis);
        }
        catch (McpSessionExpiredException) { ResetSession(); throw Step(stage, "a sessão do serviço expirou. Tente conectar novamente."); }
        finally { _gate.Release(); }
    }

    private async Task AuthorizeAsync(AuthMetadata metadata, Action<string> setStage, CancellationToken ct)
    {
        using var listener = OpenLoopbackListener(out var redirectUri);
        var state = RandomBase64Url(32);
        var verifier = RandomBase64Url(48);
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        setStage("registro do cliente");
        var registration = await RegisterClientAsync(metadata, redirectUri, ct).ConfigureAwait(false);
        var query = new Dictionary<string, string>
        {
            ["client_id"] = registration.ClientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["resource"] = _endpoint.AbsoluteUri.TrimEnd('/'),
            ["scope"] = metadata.Scopes
        };
        var loginUrl = WithQuery(metadata.AuthorizationEndpoint, query);
        setStage("autorização no navegador");
        try { Process.Start(new ProcessStartInfo(loginUrl) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { throw new CreditConnectionException("Não foi possível abrir o navegador para conectar a conta."); }

        var code = await ReceiveCodeAsync(listener, redirectUri, state, metadata.Issuer, ct).ConfigureAwait(false);
        setStage("troca de tokens");
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri,
            ["client_id"] = registration.ClientId, ["code_verifier"] = verifier,
            ["resource"] = _endpoint.AbsoluteUri.TrimEnd('/')
        };
        AddClientAuthentication(form, registration);
        var tokens = await ExchangeTokenAsync(metadata.TokenEndpoint, form, ct).ConfigureAwait(false);
        _credentials = new TokenState(registration.ClientId, registration.ClientSecret, registration.AuthMethod,
            metadata.TokenEndpoint, tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresAt);
        SaveCredentials();
        ResetSession();
        setStage("inicialização MCP");
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        setStage("descoberta da ferramenta de saldo");
        await DiscoverBalanceToolAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Never opens a browser during background polling. Returned JSON is detached from its document.</summary>
    public async Task<JsonElement> ReadBalanceAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = OperationTimeout(cancellationToken, TimeSpan.FromSeconds(40));
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_credentials is null) throw ReconnectRequired();
            await EnsureAccessTokenAsync(false, timeout.Token).ConfigureAwait(false);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await EnsureInitializedAsync(timeout.Token).ConfigureAwait(false);
                    await DiscoverBalanceToolAsync(timeout.Token).ConfigureAwait(false);
                    // Defense in depth: even an unexpected server tool list cannot authorize generation.
                    if (_balanceTool is null || !_balanceTools.Contains(_balanceTool, StringComparer.Ordinal))
                        throw new CreditConnectionException("O serviço não oferece uma consulta de saldo compatível.");
                    var result = await RpcAsync("tools/call", new { name = _balanceTool, arguments = new { } }, timeout.Token).ConfigureAwait(false);
                    if (result.ValueKind != JsonValueKind.Object)
                        throw new CreditConnectionException("O serviço retornou uma resposta de saldo incompatível.");
                    if (result.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True)
                        throw new CreditConnectionException("O serviço não conseguiu consultar o saldo. Confira a conta e a assinatura.");
                    return result;
                }
                catch (McpSessionExpiredException) when (attempt == 0) { ResetSession(); }
                catch (McpUnauthorizedException) when (attempt == 0)
                { await EnsureAccessTokenAsync(true, timeout.Token).ConfigureAwait(false); ResetSession(); }
            }
        }
        catch (McpUnauthorizedException) { InvalidateAuthorization(); throw ReconnectRequired(); }
        catch (McpSessionExpiredException) { ResetSession(); throw new CreditConnectionException("A sessão do serviço expirou. Tente atualizar os créditos."); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        { throw new CreditConnectionException("A consulta de créditos excedeu o tempo limite."); }
        catch (HttpRequestException) { throw new CreditConnectionException("Não foi possível acessar o serviço de créditos. Verifique a internet."); }
        catch (JsonException) { throw new CreditConnectionException("O serviço retornou uma resposta de saldo incompatível."); }
        finally { _gate.Release(); }
    }

    public void Disconnect()
    {
        // Serialize with polling so a completed refresh cannot restore a disconnected credential file.
        _gate.Wait();
        try { InvalidateAuthorization(); }
        finally { _gate.Release(); }
    }

    internal async Task<AuthMetadata> DiscoverAsync(CancellationToken ct)
    {
        var resourcePath = "/.well-known/oauth-protected-resource" + (_endpoint.AbsolutePath == "/" ? "" : _endpoint.AbsolutePath);
        var resourceUrl = new Uri(_endpoint.GetLeftPart(UriPartial.Authority) + resourcePath);
        var resource = await GetJsonAsync(resourceUrl, ct).ConfigureAwait(false);
        if (String(resource, "resource")?.TrimEnd('/') != _endpoint.AbsoluteUri.TrimEnd('/'))
            throw new CreditConnectionException("O serviço não confirmou o endereço oficial do conector.");
        if (!resource.TryGetProperty("authorization_servers", out var servers) || servers.ValueKind != JsonValueKind.Array)
            throw new CreditConnectionException("O serviço não informou como autorizar a conta.");
        var issuer = servers.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).FirstOrDefault(x => IsAllowedAuthUri(x));
        if (issuer is null) throw new CreditConnectionException("Endereço de autorização não reconhecido.");
        var issuerUri = new Uri(issuer);
        var locations = new[]
        {
            issuerUri.GetLeftPart(UriPartial.Authority) + "/.well-known/oauth-authorization-server" + issuerUri.AbsolutePath.TrimEnd('/'),
            issuer.TrimEnd('/') + "/.well-known/openid-configuration",
            _endpoint.GetLeftPart(UriPartial.Authority) + "/.well-known/oauth-authorization-server"
        }.Distinct();
        JsonElement auth = default;
        foreach (var location in locations)
        {
            // Magnific's RFC 8414 path answers 200 with an empty body (or drops the connection); the next
            // documented location (OpenID configuration) works, so any failure here just tries the next one.
            try { auth = await GetJsonAsync(new Uri(location), ct).ConfigureAwait(false); if (auth.ValueKind == JsonValueKind.Object) break; }
            catch (Exception ex) when (ex is CreditConnectionException or JsonException or HttpRequestException) { auth = default; }
        }
        if (auth.ValueKind != JsonValueKind.Object || String(auth, "issuer")?.TrimEnd('/') != issuer.TrimEnd('/'))
            throw new CreditConnectionException("Não foi possível validar o servidor de autorização.");
        var authorization = RequiredAuthUri(auth, "authorization_endpoint");
        var token = RequiredAuthUri(auth, "token_endpoint");
        var registration = RequiredAuthUri(auth, "registration_endpoint");
        var methods = Strings(auth, "code_challenge_methods_supported");
        if (!methods.Contains("S256", StringComparer.Ordinal))
            throw new CreditConnectionException("O serviço ainda não oferece a autorização segura necessária (PKCE).");
        // Request only identity/session scopes advertised by the protected resource. No generation scopes are added.
        var allowedScopes = Strings(resource, "scopes_supported");
        var supported = Strings(auth, "scopes_supported");
        // Magnific's 401 challenge asks for exactly "openid profile email mcp:custom-audience"; a token without
        // profile is refused at initialize. offline_access is a token-lifetime scope of the authorization server,
        // not a resource permission, so a resource need not list it. Without it Magnific's (Keycloak) login lapses
        // after ~30 min idle; ConnectAsync retries once without it if the MCP server refuses the offline token.
        var scopes = new[] { "openid", "profile", "email", "offline_access", "mcp:custom-audience" }
            .Where(s => supported.Contains(s, StringComparer.Ordinal) &&
                (allowedScopes.Contains(s, StringComparer.Ordinal) || (s == "offline_access" && _providerId == "magnific")));
        return new AuthMetadata(issuer, authorization, token, registration, string.Join(' ', scopes));
    }

    private async Task<ClientRegistration> RegisterClientAsync(AuthMetadata metadata, string redirectUri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, metadata.RegistrationEndpoint)
        {
            Content = JsonContent(new
            {
                client_name = "QuotaDesk", application_type = "native", redirect_uris = new[] { redirectUri },
                grant_types = new[] { "authorization_code", "refresh_token" }, response_types = new[] { "code" },
                token_endpoint_auth_method = "none", scope = metadata.Scopes
            })
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new CreditConnectionException("O serviço não permitiu registrar o QuotaDesk. A conexão pode exigir habilitação pelo fornecedor.");
        var json = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        var client = String(json, "client_id");
        var method = String(json, "token_endpoint_auth_method") ?? "none";
        if (string.IsNullOrWhiteSpace(client) || method != "none")
            throw new CreditConnectionException("O serviço não aceitou o registro seguro do aplicativo local.");
        return new ClientRegistration(client, null, method);
    }

    private async Task EnsureAccessTokenAsync(bool force, CancellationToken ct)
    {
        var current = _credentials ?? throw ReconnectRequired();
        if (!force && current.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(60)) return;
        if (string.IsNullOrWhiteSpace(current.RefreshToken))
        {
            if (!force && current.ExpiresAt > DateTimeOffset.UtcNow) return;
            InvalidateAuthorization();
            throw ReconnectRequired();
        }
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = current.RefreshToken,
            ["client_id"] = current.ClientId, ["resource"] = _endpoint.AbsoluteUri.TrimEnd('/')
        };
        AddClientAuthentication(form, new ClientRegistration(current.ClientId, current.ClientSecret, current.AuthMethod));
        TokenResponse tokens;
        try { tokens = await ExchangeTokenAsync(current.TokenEndpoint, form, ct).ConfigureAwait(false); }
        catch (McpUnauthorizedException) { InvalidateAuthorization(); throw ReconnectRequired(); }
        _credentials = current with
        {
            AccessToken = tokens.AccessToken, RefreshToken = tokens.RefreshToken ?? current.RefreshToken, ExpiresAt = tokens.ExpiresAt
        };
        SaveCredentials();
    }

    private async Task<TokenResponse> ExchangeTokenAsync(string endpoint, Dictionary<string, string> form, CancellationToken ct)
    {
        if (!IsAllowedAuthUri(endpoint)) throw new CreditConnectionException("Endereço de renovação da conexão não reconhecido.");
        using var response = await _http.PostAsync(endpoint, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // Only the standard OAuth error code (e.g. invalid_grant) is kept; descriptions can echo request values.
            _lastOAuthError = null;
            try { var body = await ReadJsonAsync(response, ct).ConfigureAwait(false); var code = String(body, "error");
                  if (code is { Length: > 0 and <= 40 } && code.All(c => c is (>= 'a' and <= 'z') or '_')) _lastOAuthError = code; }
            catch (Exception ex) when (ex is JsonException or CreditConnectionException or HttpRequestException) { }
            throw new McpUnauthorizedException();
        }
        if (!response.IsSuccessStatusCode) throw new CreditConnectionException("O serviço não conseguiu autorizar a conexão agora.");
        var json = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        var access = String(json, "access_token");
        if (string.IsNullOrWhiteSpace(access) || !string.Equals(String(json, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new CreditConnectionException("O serviço não forneceu uma autorização compatível.");
        var seconds = json.TryGetProperty("expires_in", out var expires) && expires.ValueKind == JsonValueKind.Number && expires.TryGetDouble(out var value) && double.IsFinite(value) && value > 0
            ? Math.Min(value, TimeSpan.FromDays(365).TotalSeconds) : 300;
        return new TokenResponse(access, String(json, "refresh_token"), DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized) return;
        var result = await RpcAsync("initialize", new
        {
            protocolVersion = ProtocolVersion, capabilities = new { },
            clientInfo = new { name = "quotadesk", title = "QuotaDesk", version = "0.3.0" }
        }, ct).ConfigureAwait(false);
        var negotiated = String(result, "protocolVersion");
        if (negotiated is not ("2024-11-05" or "2025-03-26" or "2025-06-18" or "2025-11-25"))
            throw new CreditConnectionException("O serviço utiliza uma versão MCP ainda não compatível.");
        _protocolVersion = negotiated;
        await SendRpcAsync("notifications/initialized", null, null, ct).ConfigureAwait(false);
        _initialized = true;
    }

    private async Task DiscoverBalanceToolAsync(CancellationToken ct)
    {
        if (_balanceTool is not null) return;
        string? cursor = null;
        for (var page = 0; page < 10; page++)
        {
            var result = await RpcAsync("tools/list", cursor is null ? new { } : (object)new { cursor }, ct).ConfigureAwait(false);
            if (result.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
                foreach (var tool in tools.EnumerateArray())
                {
                    var name = String(tool, "name");
                    if (name is null || !(_balanceTools.Contains(name, StringComparer.Ordinal) || _historyTools.Contains(name, StringComparer.Ordinal))) continue;
                    if (tool.TryGetProperty("inputSchema", out var schema) && schema.ValueKind == JsonValueKind.Object &&
                        schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array && required.GetArrayLength() > 0)
                        continue; // No guessed workspace/account arguments; no accidental account switching.
                    if (_historyTools.Contains(name, StringComparer.Ordinal)) _historyTool ??= name;
                    else _balanceTool ??= name;
                }
            cursor = String(result, "nextCursor");
            if (string.IsNullOrWhiteSpace(cursor)) break;
        }
        if (_balanceTool is null) throw new CreditConnectionException("O serviço não disponibilizou a consulta de saldo para esta conta.");
    }

    /// <summary>
    /// One page of the credit history (read-only), for services that publish it. Null when the service has none;
    /// InvalidDataException when it has one and it could not be read now. Called right after a balance read, on the same session.
    /// </summary>
    public async Task<JsonElement?> ReadHistoryPageAsync(long? cursor, CancellationToken cancellationToken = default)
    {
        using var timeout = OperationTimeout(cancellationToken, TimeSpan.FromSeconds(40));
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_credentials is null) throw ReconnectRequired();
            await EnsureAccessTokenAsync(false, timeout.Token).ConfigureAwait(false);
            await EnsureInitializedAsync(timeout.Token).ConfigureAwait(false);
            await DiscoverBalanceToolAsync(timeout.Token).ConfigureAwait(false);
            if (_historyTool is null || !_historyTools.Contains(_historyTool, StringComparer.Ordinal)) return null;
            object arguments = cursor is { } c ? new { size = 100, cursor = c } : new { size = 100 };
            var result = await RpcAsync("tools/call", new { name = _historyTool, arguments }, timeout.Token).ConfigureAwait(false);
            if (result.ValueKind != JsonValueKind.Object || (result.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True))
                throw new InvalidDataException("O histórico de créditos não pôde ser lido agora.");
            return result;
        }
        catch (Exception ex) when (ex is McpUnauthorizedException or McpSessionExpiredException or HttpRequestException or JsonException)
        { ResetSession(); throw new InvalidDataException("O histórico de créditos não pôde ser lido agora.", ex); } // History only refines the cycle; the balance read reports connection problems.
        finally { _gate.Release(); }
    }

    private async Task<JsonElement> RpcAsync(string method, object parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _requestId);
        return await SendRpcAsync(method, parameters, id, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> SendRpcAsync(string method, object? parameters, long? id, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method };
        if (id is not null) payload["id"] = id.Value;
        if (parameters is not null) payload["params"] = parameters;
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = JsonContent(payload) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (_credentials ?? throw ReconnectRequired()).AccessToken);
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _protocolVersion);
        if (_sessionId is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Only the standard Bearer error code (e.g. invalid_token) is kept for the diagnosis.
            _lastBearerError = response.Headers.WwwAuthenticate.Select(h => h.Parameter ?? "")
                .Select(p => System.Text.RegularExpressions.Regex.Match(p, "error=\"([a-z_]{1,40})\"").Groups[1].Value)
                .FirstOrDefault(v => v.Length > 0);
            throw new McpUnauthorizedException();
        }
        if (response.StatusCode == HttpStatusCode.NotFound && _sessionId is not null) throw new McpSessionExpiredException();
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new CreditConnectionException("A conta não autorizou a consulta de créditos. Reconecte ou confira a assinatura.");
        if (!response.IsSuccessStatusCode) throw new CreditConnectionException("O serviço de créditos está indisponível no momento.");
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessionValues))
        {
            var session = sessionValues.FirstOrDefault();
            if (session is { Length: > 0 and < 1024 } && session.All(c => c >= 0x21 && c <= 0x7e)) _sessionId = session;
            else throw new CreditConnectionException("O serviço retornou uma sessão MCP inválida.");
        }
        if (id is null) return default;
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            return await ReadSseAsync(response, id.Value, ct).ConfigureAwait(false);
        var json = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        return ExtractResult(json, id.Value);
    }

    private static async Task<JsonElement> ReadSseAsync(HttpResponseMessage response, long id, CancellationToken ct)
    {
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bounded = new BoundedReadStream(stream, MaxResponseBytes);
        using var reader = new StreamReader(bounded, Encoding.UTF8);
        var data = new StringBuilder();
        var count = 0;
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            count += Encoding.UTF8.GetByteCount(line) + 1;
            if (count > MaxResponseBytes) throw new CreditConnectionException("A resposta do serviço excedeu o limite de leitura.");
            if (line.Length == 0)
            {
                if (data.Length == 0) continue;
                using var document = JsonDocument.Parse(data.ToString());
                var json = document.RootElement;
                data.Clear();
                if (MatchesId(json, id)) return ExtractResult(json, id);
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan(5).TrimStart(' '));
            }
        }
        if (data.Length > 0)
        {
            using var document = JsonDocument.Parse(data.ToString());
            return ExtractResult(document.RootElement, id);
        }
        throw new CreditConnectionException("O serviço encerrou a consulta sem retornar o saldo.");
    }

    private static JsonElement ExtractResult(JsonElement json, long id)
    {
        if (!MatchesId(json, id)) throw new CreditConnectionException("O serviço retornou uma resposta MCP inesperada.");
        if (json.TryGetProperty("error", out _)) throw new CreditConnectionException("O serviço não conseguiu concluir a consulta MCP.");
        if (!json.TryGetProperty("result", out var result)) throw new CreditConnectionException("Resposta MCP sem resultado.");
        return result.Clone();
    }

    private static bool MatchesId(JsonElement json, long id) => json.ValueKind == JsonValueKind.Object &&
        json.TryGetProperty("id", out var actual) && actual.ValueKind == JsonValueKind.Number && actual.TryGetInt64(out var number) && number == id;

    private async Task<JsonElement> GetJsonAsync(Uri url, CancellationToken ct)
    {
        if (!IsAllowedAuthUri(url.AbsoluteUri)) throw new CreditConnectionException("Endereço de metadados não reconhecido.");
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new CreditConnectionException("Metadados de conexão indisponíveis.");
        return await ReadJsonAsync(response, ct).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
            throw new CreditConnectionException("A resposta do serviço excedeu o limite de leitura.");
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > MaxResponseBytes) throw new CreditConnectionException("A resposta do serviço excedeu o limite de leitura.");
            bytes.Write(buffer, 0, read);
        }
        using var document = JsonDocument.Parse(bytes.ToArray());
        return document.RootElement.Clone();
    }

    internal static TcpListener OpenLoopbackListener(out string redirectUri)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start(4);
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            redirectUri = $"http://127.0.0.1:{port}/callback/";
            return listener;
        }
        catch (SocketException)
        {
            listener.Dispose();
            throw new CreditConnectionException("Não foi possível abrir o retorno local de login. Tente novamente.");
        }
    }

    internal static async Task<string> ReceiveCodeAsync(TcpListener listener, string redirectUri, string expectedState, string issuer, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            using var socketTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            socketTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                // TcpListener avoids HTTP.sys URL reservations and works as a normal unelevated desktop process.
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || !IPAddress.IsLoopback(remote.Address)) continue;
                using var stream = client.GetStream();
                var query = await ReadCallbackQueryAsync(stream, new Uri(redirectUri), socketTimeout.Token).ConfigureAwait(false);
                var valid = query is not null && FixedTimeEquals(query.GetValueOrDefault("state"), expectedState);
                var code = query?.GetValueOrDefault("code");
                var returnedIssuer = query?.GetValueOrDefault("iss");
                if (returnedIssuer is not null && returnedIssuer.TrimEnd('/') != issuer.TrimEnd('/')) valid = false;
                var denied = valid && query!.ContainsKey("error");
                var success = valid && !denied && !string.IsNullOrWhiteSpace(code);
                await WriteCallbackReplyAsync(stream, success, socketTimeout.Token).ConfigureAwait(false);
                if (success) return code!;
                if (denied) throw new CreditConnectionException("A autorização foi cancelada no navegador.");
                // Unrelated or invalid local requests do not cancel or complete the real login.
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException ex) when (ex is not CreditConnectionException) { }
            catch (SocketException) { }
        }
    }

    private static async Task<Dictionary<string, string>?> ReadCallbackQueryAsync(NetworkStream stream, Uri redirect, CancellationToken ct)
    {
        const int maxHeaderBytes = 16 * 1024;
        using var bytes = new MemoryStream();
        var buffer = new byte[1024];
        string header;
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxHeaderBytes - (int)bytes.Length)), ct).ConfigureAwait(false);
            if (count == 0) return null;
            for (var i = 0; i < count; i++)
                if (buffer[i] > 126 || (buffer[i] < 32 && buffer[i] is not (9 or 10 or 13))) return null;
            bytes.Write(buffer, 0, count);
            header = Encoding.ASCII.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
            var end = header.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0) { header = header[..end]; break; }
            if (bytes.Length >= maxHeaderBytes) return null;
        }
        var lines = header.Split("\r\n", StringSplitOptions.None);
        var request = lines[0].Split(' ');
        if (request.Length != 3 || request[0] != "GET" || request[2] is not ("HTTP/1.1" or "HTTP/1.0")) return null;
        var hosts = lines.Skip(1).Where(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hosts.Length != 1 || !string.Equals(hosts[0][5..].Trim(), redirect.Authority, StringComparison.OrdinalIgnoreCase)) return null;
        var target = request[1];
        var question = target.IndexOf('?');
        if (question < 0 || target[..question] != redirect.AbsolutePath || target.Contains('#')) return null;
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in target[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            var value = pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
            if (!query.TryAdd(key, value)) return null; // Ambiguous state/code parameters are never accepted.
        }
        return query;
    }

    private static async Task WriteCallbackReplyAsync(NetworkStream stream, bool success, CancellationToken ct)
    {
        var html = success ? "<!doctype html><meta charset=\"utf-8\"><title>QuotaDesk</title><p>Login recebido. Pode fechar esta aba e voltar ao QuotaDesk.</p>"
            : "<!doctype html><meta charset=\"utf-8\"><title>QuotaDesk</title><p>Esta tentativa de login não foi concluída. Volte ao QuotaDesk.</p>";
        var bytes = Encoding.UTF8.GetBytes(html);
        var headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + (success ? "200 OK" : "400 Bad Request") + "\r\n" +
            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n" +
            "Content-Security-Policy: default-src 'none'; frame-ancestors 'none'\r\n" +
            "Connection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
        await stream.WriteAsync(headers, ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private TokenState? LoadCredentials()
    {
        try
        {
            if (!File.Exists(_tokenPath) || new FileInfo(_tokenPath).Length > 65536) return null;
            var protectedBytes = File.ReadAllBytes(_tokenPath);
            var bytes = ProtectedData.Unprotect(protectedBytes, TokenEntropy(), DataProtectionScope.CurrentUser);
            try
            {
                var state = JsonSerializer.Deserialize<TokenState>(bytes);
                return state is not null && !string.IsNullOrWhiteSpace(state.AccessToken) &&
                    !string.IsNullOrWhiteSpace(state.ClientId) && state.AuthMethod == "none" && IsAllowedAuthUri(state.TokenEndpoint) ? state : null;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException) { return null; }
    }

    private void SaveCredentials()
    {
        if (_credentials is null) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(_credentials);
        byte[] protectedBytes;
        try { protectedBytes = ProtectedData.Protect(bytes, TokenEntropy(), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        var folder = Path.GetDirectoryName(_tokenPath)!;
        var temp = _tokenPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(temp, protectedBytes);
            // An antivirus may hold the file for an instant: giving up would lose the renewed sign-in.
            for (var attempt = 1; ; attempt++)
                try { File.Move(temp, _tokenPath, overwrite: true); break; }
                catch (Exception ex) when (attempt < 8 && ex is (IOException or UnauthorizedAccessException)) { Thread.Sleep(40 * attempt); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new CreditConnectionException("Não foi possível salvar a conexão protegida no Windows."); }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    private void InvalidateAuthorization()
    {
        _credentials = null;
        ResetSession();
        try { SavedFile.Remove(_tokenPath); } // no Exists check: it hid access errors
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new CreditConnectionException("Não foi possível remover a conexão salva. Verifique a permissão da pasta do QuotaDesk."); }
    }

    private bool IsAllowedAuthUri(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) &&
        _authHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    private string RequiredAuthUri(JsonElement json, string name)
    {
        var value = String(json, name);
        if (!IsAllowedAuthUri(value)) throw new CreditConnectionException("O serviço informou um endereço de autorização não reconhecido.");
        return value!;
    }
    private static string? String(JsonElement json, string key) => json.ValueKind == JsonValueKind.Object &&
        json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string[] Strings(JsonElement json, string key) => json.ValueKind == JsonValueKind.Object &&
        json.TryGetProperty(key, out var values) && values.ValueKind == JsonValueKind.Array
        ? values.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
    private static StringContent JsonContent(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
    private static string WithQuery(string url, Dictionary<string, string> values) => url + (url.Contains('?') ? "&" : "?") +
        string.Join('&', values.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
    private static void AddClientAuthentication(Dictionary<string, string> form, ClientRegistration registration)
    {
        if (registration.AuthMethod != "none") throw new CreditConnectionException("O registro OAuth do aplicativo não é compatível.");
    }
    private static string RandomBase64Url(int count) => Base64Url(RandomNumberGenerator.GetBytes(count));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static bool FixedTimeEquals(string? actual, string expected) => actual is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected));
    private byte[] TokenEntropy() => SHA256.HashData(Encoding.UTF8.GetBytes("QuotaDesk.Mcp." + _providerId + ".v1"));
    private string? _lastOAuthError;
    private string? _lastBearerError;

    /// <summary>
    /// Explains a refused fresh token without exposing it: only the Bearer error code, whether the token names this
    /// connector as its audience and the granted scope names (never the token, subject, e-mail or other claims).
    /// </summary>
    private string TokenDiagnosis()
    {
        var parts = new List<string>();
        if (_lastBearerError is { } bearer) parts.Add(bearer);
        try
        {
            var segment = (_credentials?.AccessToken ?? "").Split('.') is { Length: 3 } jwt ? jwt[1] : null;
            if (segment is not null)
            {
                var padded = segment.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                using var claims = JsonDocument.Parse(Convert.FromBase64String(padded));
                var resource = _endpoint.AbsoluteUri.TrimEnd('/');
                var aud = claims.RootElement.TryGetProperty("aud", out var a) ? a : default;
                var audiences = aud.ValueKind == JsonValueKind.Array ? aud.EnumerateArray().Select(x => x.ToString()) :
                    aud.ValueKind == JsonValueKind.String ? [aud.GetString()!] : Enumerable.Empty<string>();
                parts.Add(audiences.Any(x => x.TrimEnd('/') == resource) ? "token destinado ao conector" : "token sem o conector como destino");
                if (claims.RootElement.TryGetProperty("scope", out var sc) && sc.ValueKind == JsonValueKind.String)
                    parts.Add("escopos: " + string.Join(' ', sc.GetString()!.Split(' ').Where(x => x.Length is > 0 and <= 40 &&
                        x.All(c => char.IsAsciiLetterLower(c) || c is ':' or '_' or '-'))));
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { }
        return parts.Count == 0 ? "." : " (" + string.Join("; ", parts) + ").";
    }
    private CreditConnectionException Step(string stage, string reason) =>
        new($"{CreditChoice.Name(_providerId)} · falha na etapa {stage}: {(reason.StartsWith(CreditChoice.Name(_providerId) + " · ", StringComparison.Ordinal) ? reason[(reason.IndexOf(": ", StringComparison.Ordinal) + 2)..] : char.ToLowerInvariant(reason[0]) + reason[1..])}");
    private static CreditConnectionException ReconnectRequired() => new("Conecte a conta pelo menu de créditos para autorizar a leitura do saldo.");
    private void ResetSession() { _sessionId = null; _balanceTool = null; _historyTool = null; _initialized = false; _protocolVersion = ProtocolVersion; }
    private CancellationTokenSource OperationTimeout(CancellationToken ct, TimeSpan duration)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        source.CancelAfter(duration);
        return source;
    }
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _http.Dispose();
        // A pending operation owns the semaphore until its finally block; leave it undisposed.
        _lifetime.Dispose();
    }

    internal sealed record AuthMetadata(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string RegistrationEndpoint, string Scopes);
    private sealed record ClientRegistration(string ClientId, string? ClientSecret, string AuthMethod);
    internal sealed record TokenState(string ClientId, string? ClientSecret, string AuthMethod, string TokenEndpoint, string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);
    private sealed record TokenResponse(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);
    private sealed class McpUnauthorizedException : Exception { }
    private sealed class McpSessionExpiredException : Exception { }

    private sealed class BoundedReadStream(Stream inner, long limit) : Stream
    {
        private long _read;
        private int Count(int count)
        {
            _read += count;
            if (_read > limit) throw new CreditConnectionException("A resposta do serviço excedeu o limite de leitura.");
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, Math.Min(count, (int)Math.Min(int.MaxValue, limit - _read + 1))));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer[..Math.Min(buffer.Length, (int)Math.Min(int.MaxValue, limit - _read + 1))], cancellationToken).ConfigureAwait(false));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>User-facing message contains no server response, URL, authorization code, or token.</summary>
internal sealed class CreditConnectionException(string message) : IOException(message);

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>Deterministic HTTP mocks; never calls vendors or opens a login window.</summary>
internal static class CreditMcpChecks
{
    public static string Run() => RunAsync().GetAwaiter().GetResult();

    public static async Task<string> RunAsync(string? temporaryRoot = null)
    {
        var output = new List<string>();
        void Check(bool passed, string label)
        {
            if (!passed) throw new InvalidOperationException("Falha no teste MCP: " + label);
            output.Add("OK: " + label);
        }
        var root = Path.Combine(temporaryRoot ?? Path.GetTempPath(), "QuotaDesk-McpChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using (var callback = CreditMcpClient.OpenLoopbackListener(out var redirect))
            using (var callbackTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var pendingCode = CreditMcpClient.ReceiveCodeAsync(callback, redirect, "expected-state", "https://clerk.higgsfield.ai", callbackTimeout.Token);
                var rejected = await CallbackAsync(redirect, "/callback/?state=wrong-state&code=must-not-leak", callbackTimeout.Token);
                Check(rejected.StartsWith("HTTP/1.1 400") && !rejected.Contains("must-not-leak") && !pendingCode.IsCompleted,
                    "callback TCP em porta aleatória ignora estado incorreto sem expor código");
                rejected = await CallbackAsync(redirect, "/wrong-path/?state=expected-state&code=must-not-leak", callbackTimeout.Token);
                Check(rejected.StartsWith("HTTP/1.1 400") && !pendingCode.IsCompleted, "callback rejeita caminho diferente mesmo com estado correto");
                rejected = await CallbackAsync(redirect, "/callback/?state=expected-state&code=must-not-leak&iss=https%3A%2F%2Fevil.invalid", callbackTimeout.Token);
                Check(rejected.StartsWith("HTTP/1.1 400") && !pendingCode.IsCompleted, "callback valida emissor OAuth quando informado");
                rejected = await CallbackAsync(redirect, "/callback/?state=wrong&state=expected-state&code=must-not-leak", callbackTimeout.Token);
                Check(rejected.StartsWith("HTTP/1.1 400") && !pendingCode.IsCompleted, "callback rejeita parâmetros de estado duplicados");
                var accepted = await CallbackAsync(redirect, "/callback/?state=expected-state&code=actual-test-code&iss=https%3A%2F%2Fclerk.higgsfield.ai", callbackTimeout.Token);
                Check(accepted.StartsWith("HTTP/1.1 200") && !accepted.Contains("actual-test-code") && await pendingCode == "actual-test-code",
                    "callback correto entrega código só ao cliente e retorna página sem segredos");
            }
            using (var callback = CreditMcpClient.OpenLoopbackListener(out var redirect))
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
            {
                try { await CreditMcpClient.ReceiveCodeAsync(callback, redirect, "state", "https://clerk.higgsfield.ai", cancellation.Token); throw new InvalidOperationException("Callback ignorou cancelamento."); }
                catch (OperationCanceledException) { Check(true, "aguardo de callback TCP respeita cancelamento"); }
            }
            WriteToken(root, "magnific", "old-access", "old-refresh", DateTimeOffset.UtcNow.AddHours(1));
            var calls = new List<string>();
            var initialized = false;
            using (var client = new CreditMcpClient("magnific", root, new HttpClient(new MockHandler(async (request, ct) =>
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var body = json.RootElement;
                var method = body.GetProperty("method").GetString()!;
                calls.Add(method);
                Check(request.RequestUri!.Host == "mcp.magnific.com" && request.Headers.Authorization?.Parameter == "old-access", "consulta enviada só ao endpoint oficial com autorização própria");
                if (method == "initialize")
                {
                    var response = Rpc(body, "{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{\"tools\":{}}}");
                    response.Headers.Add("Mcp-Session-Id", "mock-session");
                    return response;
                }
                Check(request.Headers.GetValues("Mcp-Session-Id").Single() == "mock-session", "sessão inicializada é preservada");
                if (method == "notifications/initialized") { initialized = true; return new HttpResponseMessage(HttpStatusCode.Accepted); }
                Check(initialized, "notificação initialized precede a descoberta de ferramentas");
                if (method == "tools/list")
                {
                    if (!body.GetProperty("params").TryGetProperty("cursor", out _))
                        return Rpc(body, "{\"tools\":[{\"name\":\"images_generate\"}],\"nextCursor\":\"next-page\"}");
                    var id = body.GetProperty("id").GetInt64();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\n\ndata: {\"jsonrpc\":\"2.0\",\"id\":99999,\"result\":{}}\n\ndata: {\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"tools\":[{\"name\":\"account_balance\",\"inputSchema\":{\"type\":\"object\"}}]}}\n\n", Encoding.UTF8, "text/event-stream")
                    };
                }
                Check(method == "tools/call" && body.GetProperty("params").GetProperty("name").GetString() == "account_balance", "apenas account_balance pode ser executada");
                return Rpc(body, "{\"structuredContent\":{\"credits\":{\"available\":750,\"totalPlan\":1000}}}");
            }))))
            {
                var result = await client.ReadBalanceAsync();
                var facts = CreditBalanceParsing.Parse("magnific", result);
                Check(facts.Available == 750 && facts.TotalPlan == 1000,
                    "paginação e SSE retornam saldo Magnific compatível com o parser usado no aplicativo");
                await client.ReadBalanceAsync();
                Check(calls.Count(x => x == "initialize") == 1 && calls.Count(x => x == "tools/list") == 2, "sessão e ferramenta são reutilizadas nas próximas leituras");
                client.Disconnect();
                Check(!client.IsConnected && !File.Exists(Path.Combine(root, "magnific-oauth.bin")), "desconectar remove somente o token do QuotaDesk");
            }

            WriteToken(root, "higgsfield", "expired", "refresh-one", DateTimeOffset.UtcNow.AddMinutes(-1));
            var refreshes = 0;
            using (var client = new CreditMcpClient("higgsfield", root, new HttpClient(new MockHandler(async (request, ct) =>
            {
                if (request.RequestUri!.Host == "clerk.higgsfield.ai")
                {
                    refreshes++;
                    var form = await request.Content!.ReadAsStringAsync(ct);
                    Check(form.Contains("grant_type=refresh_token") && form.Contains("refresh_token=refresh-one") && form.Contains("resource="), "renovação envia refresh token e audience do recurso");
                    Check(request.Headers.Authorization is null, "token de acesso não é encaminhado ao endpoint OAuth");
                    return Json("{\"access_token\":\"new-access\",\"refresh_token\":\"refresh-two\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
                }
                Check(request.Headers.Authorization?.Parameter == "new-access", "consultas após renovação usam o novo token");
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var body = document.RootElement;
                return BasicRpc(body, "balance");
            }))))
            {
                var result = await client.ReadBalanceAsync();
                Check(refreshes == 1 && CreditBalanceParsing.Parse("higgsfield", result).Available == 500, "token expirado é renovado e saldo Higgsfield chega ao parser do aplicativo");
            }
            var encrypted = File.ReadAllBytes(Path.Combine(root, "higgsfield-oauth.bin"));
            Check(!Encoding.UTF8.GetString(encrypted).Contains("new-access"), "arquivo salvo não contém token em texto aberto");
            var decrypted = ProtectedData.Unprotect(encrypted, Entropy("higgsfield"), DataProtectionScope.CurrentUser);
            try
            {
                var saved = JsonSerializer.Deserialize<CreditMcpClient.TokenState>(decrypted)!;
                Check(saved.RefreshToken == "refresh-two", "refresh token rotacionado é preservado sob DPAPI do usuário");
            }
            finally { CryptographicOperations.ZeroMemory(decrypted); }

            var sessionInitializations = 0;
            var sessionCalls = 0;
            using (var client = new CreditMcpClient("higgsfield", root, new HttpClient(new MockHandler(async (request, ct) =>
            {
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var body = document.RootElement;
                var method = body.GetProperty("method").GetString();
                if (method == "initialize")
                {
                    sessionInitializations++;
                    var response = BasicRpc(body, "balance");
                    response.Headers.Add("Mcp-Session-Id", "session-" + sessionInitializations);
                    return response;
                }
                if (method == "tools/call" && sessionCalls++ == 0) return new HttpResponseMessage(HttpStatusCode.NotFound);
                return BasicRpc(body, "balance");
            }))))
            {
                await client.ReadBalanceAsync();
                Check(sessionInitializations == 2 && sessionCalls == 2, "sessão expirada é inicializada novamente e leitura é repetida uma única vez");
            }

            var rejectedAccess = false;
            var forcedRefreshes = 0;
            var authorizedCalls = 0;
            using (var client = new CreditMcpClient("higgsfield", root, new HttpClient(new MockHandler(async (request, ct) =>
            {
                if (request.RequestUri!.Host == "clerk.higgsfield.ai")
                {
                    forcedRefreshes++;
                    return Json("{\"access_token\":\"forced-access\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
                }
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var body = document.RootElement;
                if (body.GetProperty("method").GetString() == "tools/call")
                {
                    authorizedCalls++;
                    if (!rejectedAccess) { rejectedAccess = true; return new HttpResponseMessage(HttpStatusCode.Unauthorized); }
                    Check(request.Headers.Authorization?.Parameter == "forced-access", "401 refaz a consulta usando autorização renovada");
                }
                return BasicRpc(body, "balance");
            }))))
            {
                await client.ReadBalanceAsync();
                Check(forcedRefreshes == 1 && authorizedCalls == 2, "401 força uma renovação e repete somente a consulta permitida");
            }

            var unsafeCalls = 0;
            using (var client = new CreditMcpClient("higgsfield", root, new HttpClient(new MockHandler(async (request, ct) =>
            {
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var body = document.RootElement;
                if (body.GetProperty("method").GetString() == "tools/list")
                    return Rpc(body, "{\"tools\":[{\"name\":\"balance_generate\"},{\"name\":\"balance\",\"inputSchema\":{\"required\":[\"workspace_id\"]}}]}");
                if (body.GetProperty("method").GetString() == "tools/call") unsafeCalls++;
                return BasicRpc(body, "balance");
            }))))
            {
                try { await client.ReadBalanceAsync(); throw new InvalidOperationException("Ferramenta não segura foi aceita."); }
                catch (CreditConnectionException) { Check(unsafeCalls == 0, "nomes parecidos e consulta que exige workspace não são executados"); }
            }

            using (var client = new CreditMcpClient("higgsfield", root, new HttpClient(new MockHandler((request, ct) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("SECRET-SERVER-BODY") })))))
            {
                try { await client.ReadBalanceAsync(); throw new InvalidOperationException("Autorização inválida foi aceita."); }
                catch (CreditConnectionException ex)
                {
                    Check(!client.IsConnected && !ex.Message.Contains("SECRET") && !File.Exists(Path.Combine(root, "higgsfield-oauth.bin")),
                        "autorização revogada limpa token salvo e mensagem não vaza corpo de resposta");
                }
            }

            WriteToken(root, "higgsfield", "valid", null, DateTimeOffset.UtcNow.AddHours(1));
            using (var client = new CreditMcpClient("higgsfield", root, new HttpClient(new MockHandler(async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }))))
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
                try { await client.ReadBalanceAsync(cancellation.Token); throw new InvalidOperationException("Cancelamento ignorado."); }
                catch (OperationCanceledException) { Check(client.IsConnected, "cancelar uma consulta interrompe HTTP sem apagar autorização válida"); }
            }
            // Real Magnific discovery: the RFC 8414 path answers 200 with an empty body; OpenID config works.
            using (var client = new CreditMcpClient("magnific", root, new HttpClient(new MockHandler((request, _) =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                return Task.FromResult(url switch
                {
                    "https://mcp.magnific.com/.well-known/oauth-protected-resource" => Json("{\"resource\":\"https://mcp.magnific.com\",\"authorization_servers\":[\"https://auth.magnific.com/realms/mcp\"],\"scopes_supported\":[\"openid\",\"profile\",\"email\",\"mcp:custom-audience\"]}"),
                    "https://auth.magnific.com/.well-known/oauth-authorization-server/realms/mcp" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("", Encoding.UTF8, "application/json") },
                    "https://auth.magnific.com/realms/mcp/.well-known/openid-configuration" => Json("{\"issuer\":\"https://auth.magnific.com/realms/mcp\",\"authorization_endpoint\":\"https://auth.magnific.com/realms/mcp/protocol/openid-connect/auth\",\"token_endpoint\":\"https://auth.magnific.com/realms/mcp/protocol/openid-connect/token\",\"registration_endpoint\":\"https://auth.magnific.com/realms/mcp/clients-registrations/openid-connect\",\"code_challenge_methods_supported\":[\"plain\",\"S256\"],\"scopes_supported\":[\"profile\",\"openid\",\"mcp:custom-audience\",\"email\",\"basic\",\"offline_access\"]}"),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound)
                });
            }))))
            {
                var metadata = await client.DiscoverAsync(CancellationToken.None);
                Check(metadata.Issuer == "https://auth.magnific.com/realms/mcp" && metadata.RegistrationEndpoint.EndsWith("/clients-registrations/openid-connect", StringComparison.Ordinal),
                    "Magnific: metadados vazios no caminho RFC 8414 passam para a configuração OpenID");
                Check(metadata.Scopes.Split(' ').Order().SequenceEqual(new[] { "email", "mcp:custom-audience", "offline_access", "openid", "profile" }),
                    "Magnific: pede os escopos do desafio 401 (openid profile email mcp:custom-audience) e offline_access");
            }
            return string.Join(Environment.NewLine, output);
        }
        finally
        {
            // The generated absolute path is confined to the OS temporary directory and holds test files only.
            foreach (var file in Directory.EnumerateFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }
    }

    private static HttpResponseMessage BasicRpc(JsonElement body, string tool)
    {
        return body.GetProperty("method").GetString() switch
        {
            "initialize" => Rpc(body, "{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{}}"),
            "notifications/initialized" => new HttpResponseMessage(HttpStatusCode.Accepted),
            "tools/list" => Rpc(body, "{\"tools\":[{\"name\":\"" + tool + "\",\"inputSchema\":{\"type\":\"object\"}}]}"),
            "tools/call" => Rpc(body, "{\"structuredContent\":{\"credits\":500,\"subscription_plan_type\":\"ultimate\"}}"),
            _ => throw new InvalidOperationException("Método inesperado no mock.")
        };
    }
    private static HttpResponseMessage Rpc(JsonElement body, string result) => Json("{\"jsonrpc\":\"2.0\",\"id\":" + body.GetProperty("id").GetInt64() + ",\"result\":" + result + "}");
    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static byte[] Entropy(string provider) => SHA256.HashData(Encoding.UTF8.GetBytes("QuotaDesk.Mcp." + provider + ".v1"));
    private static async Task<string> CallbackAsync(string redirect, string pathAndQuery, CancellationToken ct)
    {
        var uri = new Uri(redirect);
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, uri.Port, ct);
        using var stream = socket.GetStream();
        var request = Encoding.ASCII.GetBytes("GET " + pathAndQuery + " HTTP/1.1\r\nHost: " + uri.Authority + "\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(request, ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }
    private static void WriteToken(string root, string provider, string access, string? refresh, DateTimeOffset expires)
    {
        var endpoint = provider == "magnific" ? "https://auth.magnific.com/realms/mcp/protocol/openid-connect/token" : "https://clerk.higgsfield.ai/oauth/token";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new CreditMcpClient.TokenState("test-client", null, "none", endpoint, access, refresh, expires));
        try { File.WriteAllBytes(Path.Combine(root, provider + "-oauth.bin"), ProtectedData.Protect(bytes, Entropy(provider), DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private sealed class MockHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request, cancellationToken);
    }
}

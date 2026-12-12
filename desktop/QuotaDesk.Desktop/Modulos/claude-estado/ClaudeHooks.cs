using System.Text.Json.Nodes;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.ClaudeEstado;

/// <summary>
/// Inspects, installs and removes QuotaDesk's local HTTP hooks in Claude Code's settings.json.
/// Follows the same safety contract as <see cref="ClaudeConnect"/>: refuses duplicate keys or invalid JSON
/// without touching the file, changes it only through <see cref="ClaudeConnect.Change"/> (copy first, one change at a
/// time, nothing written over somebody else's), writes in UTF-8 without BOM, preserves unrelated keys and user hooks, and removes empty containers only when they
/// belonged exclusively to QuotaDesk.
/// </summary>
internal static class ClaudeHooks
{
    public enum State
    {
        NoClaudeFolder,
        NoSettingsFile,
        NotConnected,
        Partial,
        Connected,
        Unreadable
    }

    public sealed record Status(
        State State,
        string SettingsPath,
        int InstalledCount,
        int TotalCount,
        IReadOnlyList<string> MissingEvents,
        bool HasAnyOurs,
        string? Problem = null);

    public sealed record Result(
        bool Ok,
        string Message,
        string? Backup = null,
        int AddedCount = 0,
        int RemovedCount = 0);

    /// <summary>
    /// 01/12/2026: the least the field takes as whole seconds. HTTP hooks are waited for: "async" exists only on "command"
    /// hooks (code.claude.com/docs/en/hooks, "Run hooks in the background"), so this is the most a receiver that accepts
    /// and does not answer can hold each event.
    /// </summary>
    public const int HookTimeoutSeconds = 1;

    /// <summary>What every hook carries; the receiver takes nothing without it.</summary>
    public static string Authorization(string secret) => "Bearer " + secret;

    /// <summary>
    /// The events handled by <see cref="ClaudeIntegration"/> that Claude Code sends over HTTP. 01/12/2026: not
    /// SessionStart, which takes only "command" and "mcp_tool" hooks (code.claude.com/docs/en/hooks); one left by an
    /// older install is still recognised and removed.
    /// </summary>
    public static readonly string[] Events =
    [
        "UserPromptSubmit",
        "PreToolUse",
        "PostToolUse",
        "PermissionRequest",
        "Notification",
        "Stop",
        "StopFailure",
        "SessionEnd"
    ];

    public static int Port => ClaudeIntegration.Port;

    public static string UrlPrefix => $"http://127.0.0.1:{Port}/claude/";

    public static string EventUrl(string eventName) => UrlPrefix + eventName;

    public static Status Check() => Check(HostSystem.ClaudeHome, HostSystem.DataDirectory);

    /// <summary>Only while the port is this app's: otherwise the events (with the text of the request) would go to whoever has it.</summary>
    public static Result Install() => Install(HostSystem.ClaudeHome, HostSystem.DataDirectory, DateTime.Now, () => ClaudeReceiver.Current?.Verify() == true);

    public static Result Remove() => Remove(HostSystem.ClaudeHome, HostSystem.DataDirectory, DateTime.Now);

    public static Status Check(string claudeHome, string dataDirectory)
    {
        var settings = Path.Combine(claudeHome, "settings.json");
        if (!Directory.Exists(claudeHome))
            return new(State.NoClaudeFolder, settings, 0, Events.Length, Events, false);
        if (!File.Exists(settings))
            return new(State.NoSettingsFile, settings, 0, Events.Length, Events, false);

        var (root, problem) = Read(settings);
        if (root is null)
            return new(State.Unreadable, settings, 0, Events.Length, Events, false, problem);

        if (ValidateHooksStructure(root) is { } structureProblem)
            return new(State.Unreadable, settings, 0, Events.Length, Events, false, structureProblem);

        if (root["hooks"] is not JsonObject hooksObj)
            return new(State.NotConnected, settings, 0, Events.Length, Events, false);

        var secret = ClaudeSecret.Read(dataDirectory);
        var missing = new List<string>(Events.Length);
        foreach (var ev in Events)
        {
            if (!HasEventHook(hooksObj, ev, secret))
                missing.Add(ev);
        }

        var installed = Events.Length - missing.Count;
        var hasAnyOurs = HasAnyOurHooks(hooksObj);
        var state = installed == Events.Length
            ? State.Connected
            : installed > 0 || hasAnyOurs
                ? State.Partial
                : State.NotConnected;

        return new(state, settings, installed, Events.Length, missing, hasAnyOurs);
    }

    public static Result Install(string claudeHome, string dataDirectory, DateTime now, Func<bool> receiverIsOurs) =>
        SettingsFile.Exclusive(Path.Combine(claudeHome, "settings.json"),
            target => InstallNow(claudeHome, dataDirectory, now, receiverIsOurs, target), failure => new Result(false, ClaudeConnect.Explain(failure)));

    private static Result InstallNow(string claudeHome, string dataDirectory, DateTime now, Func<bool> receiverIsOurs, string target)
    {
        var settings = Path.Combine(claudeHome, "settings.json");
        if (!Directory.Exists(claudeHome))
            return new(false, $"A pasta do Claude Code não existe ({claudeHome}). Instale o Claude Code, abra-o uma vez e volte aqui. Nada foi alterado.");
        if (!receiverIsOurs())
            return new(false, $"A porta {Port} não está com o QuotaDesk (outro programa pode estar usando). Os hooks enviariam o conteúdo do Claude Code a esse programa, por isso nada foi alterado. Feche o outro programa, reinicie o QuotaDesk e tente de novo.");

        var before = Check(claudeHome, dataDirectory);
        if (before.State == State.Unreadable)
            return new(false, $"O arquivo de ajustes do Claude Code não pôde ser lido ({before.Problem}). Nada foi alterado.");
        if (before.State == State.Connected)
            return new(true, $"Os {Events.Length} hooks do QuotaDesk já estavam configurados. Nenhuma alteração foi necessária.");

        string secret;
        try
        {
            // While some hook carries the current secret, it stays; installing from nothing makes a new one.
            secret = (before.InstalledCount > 0 ? ClaudeSecret.Read(dataDirectory) : null) ?? ClaudeSecret.Create(dataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(false, $"Não foi possível guardar a chave dos hooks ({ex.Message}). O arquivo de ajustes ficou como estava.");
        }

        var added = 0;
        var done = ClaudeConnect.Change(settings, target, now, root =>
        {
            if (ValidateHooksStructure(root) is { } structureProblem)
                return $"O arquivo de ajustes do Claude Code tem um formato inesperado ({structureProblem}). Nada foi alterado.";
            added = 0;
            // Out with the ones of an older version (without the secret, another secret, SessionStart).
            RemoveOurs(root, node => !IsCurrent(node, secret));
            if (root["hooks"] is not JsonObject hooksObj) root["hooks"] = hooksObj = new JsonObject();
            foreach (var ev in Events)
            {
                if (HasEventHook(hooksObj, ev, secret)) continue;
                if (hooksObj[ev] is not JsonArray groups) hooksObj[ev] = groups = new JsonArray();
                groups.Add(new JsonObject
                {
                    ["hooks"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "http",
                            ["url"] = EventUrl(ev),
                            ["timeout"] = HookTimeoutSeconds,
                            ["headers"] = new JsonObject { ["Authorization"] = Authorization(secret) }
                        }
                    }
                });
                added++;
            }
            // Looked at again inside the change: the port may have been lost since the click.
            return receiverIsOurs() ? null : $"A porta {Port} deixou de ser do QuotaDesk. Nada foi alterado.";
        }, () => Check(claudeHome, dataDirectory).State == State.Connected);

        if (done.State != SettingsFile.State.Done) return new(false, ClaudeConnect.Explain(done), done.Backup);
        var msg = added == Events.Length
            ? $"Pronto: {added} hooks HTTP adicionados ao Claude Code. O Claude Code costuma reconhecê-los sozinho; se o estado não mudar, reinicie-o."
            : $"Pronto: {added} hook(s) que faltavam foram adicionados (total de {Events.Length} ativos). O Claude Code costuma reconhecê-los sozinho; se o estado não mudar, reinicie-o.";
        return new(true, msg, done.Backup, AddedCount: added);
    }

    public static Result Remove(string claudeHome, string dataDirectory, DateTime now) =>
        SettingsFile.Exclusive(Path.Combine(claudeHome, "settings.json"),
            target => RemoveNow(claudeHome, dataDirectory, now, target), failure => new Result(false, ClaudeConnect.Explain(failure)));

    private static Result RemoveNow(string claudeHome, string dataDirectory, DateTime now, string target)
    {
        var settings = Path.Combine(claudeHome, "settings.json");
        if (!Directory.Exists(claudeHome) || !File.Exists(settings))
            return new(false, "O arquivo de ajustes do Claude Code não existe. Nada foi alterado.");

        var removedCount = 0;
        var done = ClaudeConnect.Change(settings, target, now, root =>
        {
            if (ValidateHooksStructure(root) is { } structureProblem)
                return $"O arquivo de ajustes do Claude Code tem um formato inesperado ({structureProblem}). Nada foi alterado.";
            removedCount = RemoveOurs(root, _ => true);
            return removedCount > 0 ? null : "Os hooks do QuotaDesk não estão configurados no Claude Code. Nada foi alterado.";
        }, () => !Check(claudeHome, dataDirectory).HasAnyOurs);

        return done.State == SettingsFile.State.Done
            ? new(true, $"Removido: {removedCount} hook(s) do QuotaDesk saíram dos ajustes do Claude Code. Todos os seus outros ajustes foram preservados.", done.Backup, RemovedCount: removedCount)
            : new(false, ClaudeConnect.Explain(done), done.Backup);
    }

    /// <summary>Takes out QuotaDesk's hooks that match, and the containers that this emptied. Answers how many.</summary>
    private static int RemoveOurs(JsonObject root, Func<JsonNode?, bool> which)
    {
        if (root["hooks"] is not JsonObject hooksObj) return 0;
        var removedCount = 0;
        foreach (var eventKey in hooksObj.Select(kv => kv.Key).ToArray())
        {
            if (hooksObj[eventKey] is not JsonArray groups) continue;
            var removedInEvent = false;
            for (var i = groups.Count - 1; i >= 0; i--)
            {
                if (groups[i] is not JsonObject group || group["hooks"] is not JsonArray inner) continue;
                var removedInGroup = false;
                for (var j = inner.Count - 1; j >= 0; j--)
                {
                    if (!IsOurHook(inner[j]) || !which(inner[j])) continue;
                    inner.RemoveAt(j);
                    removedInGroup = removedInEvent = true;
                    removedCount++;
                }
                // Drop the matcher group only when removing our hook emptied it and it has no extra custom fields.
                if (removedInGroup && inner.Count == 0 && group.All(kv => kv.Key is "hooks" or "matcher")) groups.RemoveAt(i);
            }
            // Drop the event array only when QuotaDesk owned what was removed from it and nothing else remains.
            if (removedInEvent && groups.Count == 0) hooksObj.Remove(eventKey);
        }
        // Drop the "hooks" key only when removing our hooks emptied it completely.
        if (removedCount > 0 && hooksObj.Count == 0) root.Remove("hooks");
        return removedCount;
    }

    // ---------------------------------------------------------------- inspection helpers

    private static string? ValidateHooksStructure(JsonObject root)
    {
        if (!root.TryGetPropertyValue("hooks", out var hooksNode) || hooksNode is null)
            return null;
        if (hooksNode is not JsonObject hooksObj)
            return "a chave \"hooks\" não é um objeto JSON";
        foreach (var ev in Events)
        {
            if (hooksObj.TryGetPropertyValue(ev, out var evNode) && evNode is not null && evNode is not JsonArray)
                return $"o evento \"{ev}\" em \"hooks\" não é uma lista";
        }
        return null;
    }

    /// <summary>Of this version and this installation: an event that is sent, with the secret and the timeout of now.</summary>
    private static bool IsCurrent(JsonNode? node, string? secret) =>
        secret is not null && node is JsonObject hook &&
        string.Equals(HookType(hook), "http", StringComparison.OrdinalIgnoreCase) &&
        Events.Any(ev => HookUrl(hook) == EventUrl(ev)) &&
        hook["timeout"] is JsonValue time && time.TryGetValue<int>(out var seconds) && seconds == HookTimeoutSeconds &&
        hook["headers"] is JsonObject headers && headers["Authorization"] is JsonValue value &&
        value.TryGetValue<string>(out var sent) && sent == Authorization(secret);

    private static bool HasEventHook(JsonObject hooksObj, string eventName, string? secret)
    {
        if (hooksObj[eventName] is not JsonArray groups)
            return false;

        var expectedUrl = EventUrl(eventName);
        foreach (var groupNode in groups)
        {
            if (groupNode is not JsonObject group || group["hooks"] is not JsonArray inner)
                continue;
            // A matcher group with a non-empty matcher only fires for matching tools; QuotaDesk hooks must match all.
            if (group["matcher"] is JsonValue matcherVal && matcherVal.TryGetValue<string>(out var matcher) && !string.IsNullOrWhiteSpace(matcher))
                continue;
            foreach (var hookNode in inner)
            {
                if (IsCurrent(hookNode, secret) &&
                    string.Equals(HookUrl(hookNode), expectedUrl, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private static bool HasAnyOurHooks(JsonObject hooksObj)
    {
        foreach (var kv in hooksObj)
        {
            if (kv.Value is not JsonArray groups) continue;
            foreach (var groupNode in groups)
            {
                if (groupNode is not JsonObject group || group["hooks"] is not JsonArray inner) continue;
                foreach (var hookNode in inner)
                {
                    if (IsOurHook(hookNode)) return true;
                }
            }
        }
        return false;
    }

    internal static bool IsOurHook(JsonNode? node) => IsOurUrl(HookUrl(node));

    internal static bool IsOurUrl(string? url) =>
        url is not null && url.StartsWith(UrlPrefix, StringComparison.OrdinalIgnoreCase);

    private static string? HookUrl(JsonNode? node) =>
        node is JsonObject obj && obj["url"] is JsonValue value && value.TryGetValue<string>(out var url) ? url : null;

    private static string? HookType(JsonNode? node) =>
        node is JsonObject obj && obj["type"] is JsonValue value && value.TryGetValue<string>(out var type) ? type : null;

    private static (JsonObject? Root, string? Problem) Read(string path) =>
        ClaudeConnect.ReadJsonObject(path, missingIsEmpty: false);
}

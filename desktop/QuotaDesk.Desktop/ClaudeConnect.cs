using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageMonitor;

namespace QuotaDesk.Desktop;

/// <summary>
/// Connects Claude Code to QuotaDesk on macOS and Linux: the statusLine script (claude-statusline.sh, the same file the
/// Windows app ships) is put in QuotaDesk's data folder and the "statusLine" entry of ~/.claude/settings.json is pointed
/// at it. Everything else in the settings stays as it was, and a copy of the file is made first. Nothing here runs by
/// itself: only the buttons of the "Conectar o Claude Code" window call it.
/// </summary>
internal static class ClaudeConnect
{
    public enum State { NotConnected, Connected, OtherStatusLine, NoClaudeFolder, Unreadable }

    public sealed record Status(State State, string SettingsPath, string ScriptPath, string? OtherCommand = null, string? Problem = null);

    public sealed record Result(bool Ok, string Message, string? Backup = null);

    private const string ScriptName = "claude-statusline.sh";

    public static string ScriptPath(string dataDirectory) => Path.Combine(dataDirectory, ScriptName);

    /// <summary>The command Claude Code runs: the script through sh, its path in single quotes (spaces, accents).</summary>
    public static string Command(string scriptPath) => "sh '" + scriptPath.Replace("'", "'\\''") + "'";

    public static Status Check() => Check(HostSystem.ClaudeHome, HostSystem.DataDirectory);
    public static Result Connect() => Connect(HostSystem.ClaudeHome, HostSystem.DataDirectory, DateTime.Now);
    public static Result Disconnect() => Disconnect(HostSystem.ClaudeHome, HostSystem.DataDirectory, DateTime.Now);

    public static Status Check(string claudeHome, string dataDirectory)
    {
        var settings = Path.Combine(claudeHome, "settings.json");
        var script = ScriptPath(dataDirectory);
        if (!Directory.Exists(claudeHome)) return new(State.NoClaudeFolder, settings, script);
        var (root, problem) = Read(settings);
        if (root is null) return new(State.Unreadable, settings, script, Problem: problem);
        var command = CommandOf(root);
        if (command is null) return new(State.NotConnected, settings, script);
        if (command == Command(script) && File.Exists(script)) return new(State.Connected, settings, script);
        // An entry of QuotaDesk itself from another place (the data folder moved, the script is gone): just not connected.
        return IsOurs(command) ? new(State.NotConnected, settings, script) : new(State.OtherStatusLine, settings, script, OtherCommand: command);
    }

    public static Result Connect(string claudeHome, string dataDirectory, DateTime now) =>
        SettingsFile.Exclusive(Path.Combine(claudeHome, "settings.json"),
            target => ConnectNow(claudeHome, dataDirectory, now, target), failure => new Result(false, Explain(failure)));

    private static Result ConnectNow(string claudeHome, string dataDirectory, DateTime now, string target)
    {
        var settings = Path.Combine(claudeHome, "settings.json");
        if (!Directory.Exists(claudeHome))
            return new(false, $"A pasta do Claude Code não existe ({claudeHome}). Instale o Claude Code, abra-o uma vez e volte aqui. Nada foi alterado.");
        var (root, problem) = Read(settings);
        if (root is null) return new(false, $"O arquivo de ajustes do Claude Code não pôde ser lido ({problem}). Nada foi alterado.");

        var script = ScriptPath(dataDirectory);
        try
        {
            if (Images.Text(ScriptName) is not { Length: > 0 } text) return new(false, "O script do statusLine não veio junto com o app. Nada foi alterado.");
            Directory.CreateDirectory(dataDirectory);
            SettingsFile.Replace(script, new UTF8Encoding(false).GetBytes(text.Replace("\r\n", "\n")),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(false, $"Não foi possível gravar o script do statusLine ({ex.Message}). O arquivo de ajustes ficou como estava.");
        }

        var done = Change(settings, target, now, fresh =>
        {
            // An existing entry keeps whatever else it had (for example "padding"); only its type and command change.
            if (fresh["statusLine"] is JsonObject line) { line["type"] = "command"; line["command"] = Command(script); }
            else fresh["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = Command(script) };
            return null;
        }, () => Check(claudeHome, dataDirectory).State == State.Connected);
        return done.State == SettingsFile.State.Done
            ? new(true, "Pronto. Abra (ou reinicie) o Claude Code: os limites aparecem no cartão depois da primeira resposta dele.", done.Backup)
            : new(false, Explain(done), done.Backup);
    }

    public static Result Disconnect(string claudeHome, string dataDirectory, DateTime now) =>
        SettingsFile.Exclusive(Path.Combine(claudeHome, "settings.json"),
            target => DisconnectNow(claudeHome, dataDirectory, now, target), failure => new Result(false, Explain(failure)));

    private static Result DisconnectNow(string claudeHome, string dataDirectory, DateTime now, string target)
    {
        var settings = Path.Combine(claudeHome, "settings.json");
        const string notOurs = "A linha de status do Claude Code não é a do QuotaDesk. Nada foi alterado.";
        if (!File.Exists(settings)) return new(false, notOurs);
        var done = Change(settings, target, now, fresh =>
        {
            if (CommandOf(fresh) is not { } command || !IsOurs(command)) return notOurs;
            fresh.Remove("statusLine");
            return null;
        });
        return done.State == SettingsFile.State.Done
            ? new(true, "Desconectado: a linha de status do QuotaDesk saiu dos ajustes do Claude Code.", done.Backup)
            : new(false, Explain(done), done.Backup);
    }

    /// <summary>
    /// The one way statusLine and hooks are changed in ~/.claude/settings.json: <paramref name="edit"/> works on what is in
    /// the file now (inside the lock of <see cref="SettingsFile"/>) and answers why not, or null.
    /// </summary>
    internal static SettingsFile.Result Change(string settings, string target, DateTime now, Func<JsonObject, string?> edit, Func<bool>? verify = null) =>
        SettingsFile.Commit(settings, text =>
        {
            var (root, problem) = text is null ? (new JsonObject(), null) : ParseJsonObject(text);
            if (root is null) return SettingsFile.Edit.No($"O arquivo de ajustes do Claude Code não pôde ser lido ({problem}). Nada foi alterado.");
            return edit(root) is { } refusal ? SettingsFile.Edit.No(refusal) : SettingsFile.Edit.To(root.ToJsonString(Indented) + "\n");
        }, (bytes, _) => SettingsFile.NewCopy($"{settings}.quotadesk-{now:yyyyMMdd-HHmmss}", bytes), verify, target);

    /// <summary>What a change that did not end well says to the user.</summary>
    internal static string Explain(SettingsFile.Result done) => done.State switch
    {
        SettingsFile.State.Refused => done.Problem ?? "Nada foi alterado.",
        SettingsFile.State.Changed => "Outro programa mudou o arquivo de ajustes do Claude Code durante a operação. O que ele gravou foi mantido e nada foi alterado; tente de novo.",
        SettingsFile.State.ChangedAfter => "Outro programa gravou o arquivo de ajustes do Claude Code logo depois. O que ele gravou foi mantido; confira a situação acima e tente de novo se precisar.",
        SettingsFile.State.Undone => "A gravação não pôde ser confirmada; o arquivo de ajustes voltou a ser o de antes.",
        _ when done.Published => $"A gravação foi feita, mas não pôde ser confirmada ({done.Problem}). Confira a situação acima.",
        _ => $"Não foi possível concluir ({done.Problem}). O arquivo de ajustes ficou como estava."
    };

    private static bool IsOurs(string command) => command.Contains(ScriptName, StringComparison.Ordinal);

    private static string? CommandOf(JsonObject root) =>
        root["statusLine"] is JsonObject line && line["command"] is JsonValue value && value.TryGetValue<string>(out var command) ? command : null;

    /// <summary>The settings as an object. A missing or empty file is an empty object; anything else that is not strict JSON without comments/trailing commas/duplicate keys is refused.</summary>
    private static (JsonObject? Root, string? Problem) Read(string path) => ReadJsonObject(path, missingIsEmpty: true);

    /// <summary>
    /// Shared strict JSON reader for ~/.claude/settings.json (used by both statusLine and HTTP hooks).
    /// Refuses files containing comments (which re-serialization would silently strip), trailing commas,
    /// duplicate keys at any depth, invalid JSON, or non-object roots so the file stays byte-for-byte intact.
    /// </summary>
    internal static (JsonObject? Root, string? Problem) ReadJsonObject(string path, bool missingIsEmpty)
    {
        try
        {
            if (!File.Exists(path))
                return missingIsEmpty ? (new JsonObject(), null) : (null, "o arquivo não existe");
            return ParseJsonObject(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ex.Message); }
    }

    /// <summary>The rules of <see cref="ReadJsonObject"/> over a text already read.</summary>
    internal static (JsonObject? Root, string? Problem) ParseJsonObject(string text)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text)) return (new JsonObject(), null);
            if (HasJsonComments(text))
                return (null, "o arquivo tem comentários (// ou /* */) que seriam apagados ao gravar; remova-os ou edite à mão");

            var strict = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false };
            try
            {
                using var document = JsonDocument.Parse(text, strict);
                if (RepeatedKey(document.RootElement) is { } key) return (null, $"a chave \"{key}\" aparece duas vezes");
                if (document.RootElement.ValueKind != JsonValueKind.Object) return (null, "o conteúdo não é um objeto JSON");
            }
            catch (JsonException ex)
            {
                if (ParsesOnlyWithTrailingCommas(text))
                    return (null, "o arquivo tem vírgula sobrando (fora do JSON padrão) e não será regravado automaticamente");
                return (null, "JSON inválido: " + ex.Message);
            }

            var node = JsonNode.Parse(text, documentOptions: strict);
            return node is JsonObject root ? (root, null) : (null, "o conteúdo não é um objeto JSON");
        }
        catch (JsonException ex) { return (null, "JSON inválido: " + ex.Message); }
        // Whatever else the reading of a strange file throws is also only an unreadable file.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return (null, "JSON inválido: " + ex.Message); }
    }

    private static bool HasJsonComments(string text)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Allow,
                AllowTrailingCommas = true
            });
            while (reader.Read())
                if (reader.TokenType == JsonTokenType.Comment) return true;
        }
        catch (JsonException) { }
        return false;
    }

    private static bool ParsesOnlyWithTrailingCommas(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = true
            });
            return true;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>The first key that an object of the file has twice, at any depth; null when there is none.</summary>
    private static string? RepeatedKey(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name)) return property.Name;
                if (RepeatedKey(property.Value) is { } inner) return inner;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (RepeatedKey(item) is { } inner) return inner;
        }
        return null;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };
}

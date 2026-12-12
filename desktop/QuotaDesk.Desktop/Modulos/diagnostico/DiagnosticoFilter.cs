using System.Globalization;
using System.Text;

namespace QuotaDesk.Desktop.Modulos.Diagnostico;

internal static class DiagnosticoFilter
{
    internal const int MaxLines = 20;
    internal const int MaxBytes = 64 * 1024;
    private const string Omitted = "[detalhe omitido]";

    internal const string Other = "Outro";
    private const string Stamp = "yyyy-MM-dd HH:mm:ss";
    // Some cultures write the time with dots (ErrorLog uses the current culture).
    private static readonly string[] Stamps = [Stamp, "yyyy-MM-dd HH.mm.ss"];

    // Closed lists: only these fixed texts can leave. A new log category enters here or shows up as "Outro".
    private static readonly string[] ModuleIds =
        ["configuracoes", "claude-estado", "avisos", "historico", "computador", "animacoes", "diagnostico", "exemplo"];
    private static readonly string[] ModuleTypes =
        ["ConfiguracoesModule", "ClaudeEstadoModule", "AvisosModule", "HistoricoModule", "ComputadorModule",
         "AnimacoesModule", "DiagnosticoModule", "ExemploModule"];

    private static readonly string[] Categories = BuildCategories();

    private static string[] BuildCategories()
    {
        List<string> all =
        [
            "Início", "Início automático", "Instância única", "Instância única: socket", "Instância única: pedido",
            "Encerramento: janelas", "Encerramento: bandeja", "Encerramento: janela de módulo", "Bandeja",
            "Painel", "Painel: atualização", "Painel: posição", "Painel: posicionador",
            "Animação: quadro", "Animação: estado", "Animação: intervalo", "Animação: primeiro quadro",
            "Aviso", "Aviso nativo", "Aviso próprio", "Aviso próprio: queda para Kit.Notice", "Aviso: fechamento", "Aviso: posição",
            "Claude: conferência dos ajustes", "Claude: restauração dos ajustes", "Claude hooks: restauração dos ajustes",
            "Codex", "Codex: leitura da cota", "Antigravity: sem acesso ao processo, usando PID e nome (aviso único)",
            "Histórico: leitura", "Módulo: tarefa de tela", "Cartão de módulo: selo",
            "Ajustes: temporário", "Configurações: id do cartão", "Configurações: cartão pc",
            "Cartão ComputadorCard", "Cartão ExemploCard", "fatal", "task"
        ];
        foreach (var tool in new[] { "Codex e Work", "Claude Code", "Antigravity" })
            all.AddRange([tool, $"{tool}: não iniciou", $"{tool}: leitura", $"{tool}: atualização", $"{tool}: encerramento"]);
        foreach (var id in ModuleIds.Concat(ModuleTypes))
            foreach (var what in new[] { "início", "leitura", "encerramento", "menu", "cartões", "InApp", "Order", "Id" })
                all.Add($"Módulo {id}: {what}");
        foreach (var type in ModuleTypes) all.Add($"Módulo {type}: não pôde ser criado");
        foreach (var command in new[] { "open", "toggle", "refresh", "collect", "connect", "connection-changed", "autostart", "quit" })
            all.Add($"Módulo: comando {command}");
        foreach (var card in new[] { "pc", "exemplo" })
        {
            foreach (var what in new[] { "desenho", "detalhes", "clique", "rolagem" }) all.Add($"Cartão {card}: {what}");
            foreach (var what in new[] { "disponibilidade", "nome", "cor" }) all.Add($"Configurações: {what} de {card}");
        }
        foreach (var header in new[] { "Configurações…", "Diagnóstico…", "Histórico…", "Exemplo…" })
            foreach (var what in new[] { "estado", "ativo", "clique" }) all.Add($"Menu {header}: {what}");
        // The specific ones before the generic ones ("Painel: posição" before "Painel").
        return [.. all.Distinct(StringComparer.Ordinal).OrderByDescending(c => c.Length).ThenBy(c => c, StringComparer.Ordinal)];
    }

    private static readonly (string Type, string Label)[] Reasons =
    [
        ("System.IO.FileNotFoundException", "arquivo não encontrado"),
        ("System.IO.DirectoryNotFoundException", "pasta não encontrada"),
        ("System.UnauthorizedAccessException", "acesso negado"),
        ("System.TimeoutException", "tempo esgotado"),
        ("System.Text.Json.JsonException", "JSON inválido"),
        ("System.PlatformNotSupportedException", "recurso indisponível neste sistema"),
        ("System.Net.Sockets.SocketException", "falha de conexão"),
        ("System.IO.IOException", "falha de leitura ou gravação"),
        ("System.DllNotFoundException", "biblioteca do sistema não encontrada"),
        ("System.EntryPointNotFoundException", "função do sistema não encontrada"),
        ("System.TypeInitializationException", "componente não pôde ser iniciado"),
        ("System.ComponentModel.Win32Exception", "falha ao chamar o sistema"),
        ("System.InvalidOperationException", "operação inválida"),
        ("System.NotSupportedException", "operação não suportada"),
        ("System.ObjectDisposedException", "recurso já encerrado"),
        ("System.OperationCanceledException", "operação cancelada"),
        ("System.Threading.Tasks.TaskCanceledException", "operação cancelada"),
        ("System.NullReferenceException", "referência nula"),
        ("System.ArgumentException", "argumento inválido"),
        ("System.ArgumentNullException", "argumento inválido"),
        ("System.ArgumentOutOfRangeException", "argumento fora da faixa"),
        ("System.IndexOutOfRangeException", "índice fora da faixa"),
        ("System.Collections.Generic.KeyNotFoundException", "chave não encontrada"),
        ("System.FormatException", "formato inválido"),
        ("System.OverflowException", "número fora da faixa")
    ];

    private static bool Header(string raw, out DateTime time, out string body)
    {
        body = "";
        time = default;
        if (raw.Length < 22 || raw[0] != '[' ||
            !DateTime.TryParseExact(raw.AsSpan(1, 19), Stamps, CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            return false;
        var suffix = raw.AsSpan(20);
        var start = suffix.StartsWith(" · core] ", StringComparison.Ordinal) ? 29
            : suffix.StartsWith("] ", StringComparison.Ordinal) ? 22 : 0;
        if (start == 0) return false;
        body = raw[start..];
        return true;
    }

    // Rebuild from a validated timestamp and fixed labels. Never export exception text or stack frames.
    internal static string Line(string raw)
    {
        if (!Header(raw, out var time, out var body)) return Omitted;
        var at = $"[{time.ToString(Stamp, CultureInfo.InvariantCulture)}]";
        foreach (var category in Categories)
        {
            var prefix = category + ": ";
            if (body.StartsWith(prefix, StringComparison.Ordinal)) return $"{at} {category} · {Reason(body.AsSpan(prefix.Length))}";
        }
        // Known header, unknown category: when it happened is safe, what it says is not.
        return $"{at} {Other} · {Omitted}";
    }

    private static string Reason(ReadOnlySpan<char> detail)
    {
        // "Type", "Type: message" or "Type (code): message" (sockets and native calls).
        foreach (var (type, label) in Reasons)
            if (detail.StartsWith(type, StringComparison.Ordinal) && detail[type.Length..] is var rest &&
                (rest.IsEmpty || rest.StartsWith(": ") || rest.StartsWith(" (")))
                return label;
        // The only ErrorLog.Note of the app (TrayProbe).
        return detail.StartsWith("sem barramento de sessão (", StringComparison.Ordinal) ? "sem barramento de sessão" : Omitted;
    }
    internal static string ReadTail(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            var start = Math.Max(0, length - MaxBytes);
            file.Position = start;
            var buffer = new byte[(int)(length - start)];
            var read = file.ReadAtLeast(buffer, buffer.Length, false);
            var raw = Encoding.UTF8.GetString(buffer, 0, read);
            // The first line may be incomplete when reading a bounded suffix.
            if (start > 0)
                raw = raw.IndexOf('\n') is var newline && newline >= 0 ? raw[(newline + 1)..] : "";

            // One entry per record: the lines of the stack that follow the header take no place of the 20.
            var lines = raw.Split('\n').Select(line => line.TrimEnd('\r'))
                .Where(line => Header(line, out _, out _)).TakeLast(MaxLines).Select(Line).ToArray();
            return lines.Length > 0 ? string.Join("\n", lines)
                : length == 0 ? "Sem linhas recentes." : "O registro tem conteúdo, mas nenhuma linha recente pôde ser reconhecida.";
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return "Sem registro de erros.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Não foi possível ler o registro de erros.";
        }
    }
}

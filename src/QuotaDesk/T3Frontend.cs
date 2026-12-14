using System.Security.Cryptography;
using System.Text.Json;

namespace AIUsageMonitor;

// Export only the locally installed static client, never browser data or desktop settings.
internal static class T3Frontend
{
    internal const string Version = "0.1.16";
    private const string ServerHash = "061ad6b147332a20af923c9a2a8f7ec97868912e6eba9c861cf58819fd82af07";

    internal static string Prepare(string archive, string root)
    {
        using var file = File.OpenRead(archive);
        if (Convert.ToHexStringLower(SHA256.HashData(file)) != ServerHash)
            throw new InvalidDataException("Esta edição do T3 não corresponde à versão 0.1.16 x64 compatível. Continue usando a interface incluída.");
        file.Position = 0;
        using var input = new BinaryReader(file);
        input.ReadUInt32();
        long start = 8L + input.ReadUInt32();
        input.ReadUInt32();
        using var header = JsonDocument.Parse(input.ReadBytes(input.ReadInt32()));
        var dir = header.RootElement;
        foreach (string segment in new[] { "apps", "server", "dist", "client" })
            dir = dir.GetProperty("files").GetProperty(segment);

        string path = Path.Combine(root, "T3-" + Version);
        if (Directory.Exists(path))
            throw new IOException("Esta pasta já existe e foi preservada. Para gerar uma nova interface, renomeie a anterior.\n" + path);
        string staging = path + "-" + Guid.NewGuid().ToString("N");
        void Export(JsonElement node, string parent)
        {
            Directory.CreateDirectory(parent);
            foreach (var entry in node.GetProperty("files").EnumerateObject())
            {
                if (entry.Name is "." or ".." || entry.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Nome de arquivo inválido.");
                var output = Path.Combine(parent, entry.Name);
                if (entry.Value.TryGetProperty("files", out _)) { Export(entry.Value, output); continue; }
                file.Position = start + long.Parse(entry.Value.GetProperty("offset").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                var bytes = input.ReadBytes(entry.Value.GetProperty("size").GetInt32());
                if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != entry.Value.GetProperty("integrity").GetProperty("hash").GetString())
                    throw new InvalidDataException("Arquivo da interface incompleto.");
                File.WriteAllBytes(output, bytes);
            }
        }
        Export(dir, staging);
        string styles = Directory.CreateDirectory(Path.Combine(staging, "qd")).FullName;
        foreach (var name in new[] { "barra-lateral.css", "t3-ptbr.js", "workspace.js" })
        {
            using var stream = typeof(T3Frontend).Assembly.GetManifestResourceStream("t3." + name)
                ?? throw new InvalidDataException("Recurso de interface indisponível.");
            using var dest = File.Create(Path.Combine(styles, name));
            stream.CopyTo(dest);
        }
        var index = Path.Combine(staging, "index.html");
        var html = File.ReadAllText(index);
        var catalog = Path.GetFileName(Directory.GetFiles(Path.Combine(staging, "assets"), "pt-BR-*.js").Single());
        var additions = $"""
            <head>
            <link rel="stylesheet" href="/qd/barra-lateral.css">
            <script data-qd-t3ptbr data-catalogo="{catalog}" src="/qd/t3-ptbr.js"></script>
            <script defer src="/qd/workspace.js"></script>
            """;
        File.WriteAllText(index, html.Replace("<head>", additions, StringComparison.Ordinal));
        Directory.Move(staging, path);
        return path;
    }
}

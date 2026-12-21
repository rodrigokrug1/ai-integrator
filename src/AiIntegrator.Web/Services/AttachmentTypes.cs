namespace AiIntegrator.Web.Services;

/// <summary>Arquivo recebido pelo portal, ainda em memória, antes de ir para a pasta do chat.</summary>
public sealed record UploadedFile(string Name, string ContentType, byte[] Content);

/// <summary>
/// Tipos aceitos como anexo: imagens e PDF (lidos pelos modelos multimodais e pelo Claude Code)
/// e arquivos de texto/código (embutidos na mensagem). O tipo sai da extensão, não do navegador.
/// </summary>
public static class AttachmentTypes
{
    public const long MaxBytes = 20 * 1024 * 1024;
    public const int MaxFilesPerMessage = 10;

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".pdf"] = "application/pdf",
        [".json"] = "application/json",
        [".xml"] = "application/xml",
        [".yml"] = "application/x-yaml",
        [".yaml"] = "application/x-yaml",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".log", ".cs", ".csproj", ".sln", ".slnx", ".razor", ".cshtml",
        ".js", ".jsx", ".ts", ".tsx", ".css", ".scss", ".html", ".sql", ".sh", ".ps1", ".http", ".toml", ".ini", ".editorconfig"
    };

    public const string Accept = "image/*,.pdf,.txt,.md,.csv,.log,.json,.xml,.yml,.yaml,.cs,.razor,.js,.jsx,.ts,.tsx,.css,.html,.sql,.http";

    /// <summary>Tipo do arquivo, ou null se não for aceito.</summary>
    public static string? Resolve(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (Known.TryGetValue(ext, out var type)) return type;
        return TextExtensions.Contains(ext) ? "text/plain" : null;
    }

    public const string Supported = "imagens (PNG, JPG, GIF, WebP), PDF e arquivos de texto ou código";
}

using System.Text;

namespace AiIntegrator;

/// <summary>Grava a conversa em Markdown (runs/&lt;projeto&gt;/&lt;RunId&gt;.md), legível fora do portal.</summary>
public sealed class TranscriptFile
{
    public string FilePath { get; }

    public TranscriptFile(string runsDir, string runId)
    {
        Directory.CreateDirectory(runsDir);
        FilePath = Path.Combine(runsDir, $"{runId}.md");

        var header = File.Exists(FilePath)
            ? $"---\n\n# Sessão retomada em {DateTime.Now:dd/MM/yyyy HH:mm}\n\n"
            : $"# Sessão {runId}\n\n";
        File.AppendAllText(FilePath, header, Encoding.UTF8);
    }

    public void Append(TurnMessage message)
    {
        var meta = Meta(message);
        var header = meta.Length > 0 ? $"## {message.Speaker} _({meta})_" : $"## {message.Speaker}";
        File.AppendAllText(FilePath, $"{header}\n\n{message.Text}\n\n", Encoding.UTF8);
    }

    public static string Meta(TurnMessage message) =>
        string.Join(" | ", new[] { message.CostUsd is { } c ? $"US$ {c:0.0000}" : null, message.Usage }
            .Where(s => s is not null));
}

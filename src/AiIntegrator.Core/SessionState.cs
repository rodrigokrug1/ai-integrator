using System.Text.Json;

namespace AiIntegrator;

/// <summary>Uma fala da conversa. Custo e uso só existem para falas de agentes.</summary>
public sealed record TurnMessage(string Speaker, string Text)
{
    public DateTime At { get; init; } = DateTime.Now;
    public decimal? CostUsd { get; init; }
    public string? Usage { get; init; }
    public List<Attachment>? Attachments { get; init; }
}

/// <summary>Arquivo enviado no chat. Path é absoluto, na pasta de anexos do chat.</summary>
public sealed record Attachment(string Name, string Path, string ContentType, long Size)
{
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
    public bool IsPdf => ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase);
    public bool IsText => ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                          || ContentType is "application/json" or "application/xml" or "application/x-yaml";
}

/// <summary>
/// Tudo o que é preciso para retomar uma sessão: a conversa, de onde parou,
/// o session_id de cada Claude Code e o histórico de cada modelo via API.
/// Salvo em runs/&lt;RunId&gt;.json após cada fala.
/// </summary>
public sealed class SessionState
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string RunId { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string MissionPreview { get; set; } = "";
    /// <summary>Assunto do chat (tirado da primeira mensagem; pode ser renomeado).</summary>
    public string Title { get; set; } = "";
    public int Round { get; set; } = 1;
    public int NextAgentIndex { get; set; }
    public int ConsecutiveStops { get; set; }
    public bool Finished { get; set; }
    public Dictionary<string, int> LastSeen { get; set; } = [];
    public Dictionary<string, decimal> Costs { get; set; } = [];
    /// <summary>Estado opaco de cada agente (session_id do Claude Code, histórico do Muse).</summary>
    public Dictionary<string, string?> AgentStates { get; set; } = [];
    public List<TurnMessage> Messages { get; set; } = [];

    public static SessionState New(string mission) => new()
    {
        RunId = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"),
        StartedAt = DateTime.Now,
        MissionPreview = mission.Split('\n', 2)[0].TrimStart('#', ' ').Trim()
    };

    /// <summary>Chat novo, com título tirado da primeira mensagem.</summary>
    public static SessionState NewChat(string firstMessage)
    {
        var state = New(firstMessage);
        state.Title = TitleFrom(firstMessage);
        state.MissionPreview = state.Title;
        return state;
    }

    public static string TitleFrom(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "Novo chat";
        line = line.TrimStart('#', ' ');
        return line.Length > 60 ? line[..57].TrimEnd() + "…" : line;
    }

    /// <summary>Título para exibir: o do chat ou, em sessões antigas do console, o início da missão.</summary>
    public string DisplayTitle => Title.Length > 0 ? Title : MissionPreview.Length > 0 ? MissionPreview : RunId;

    public static string PathFor(string runsDir, string runId) => Path.Combine(runsDir, $"{runId}.json");

    public static SessionState Load(string path) =>
        JsonSerializer.Deserialize<SessionState>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidOperationException($"Estado de sessão inválido: {path}");

    /// <summary>Grava em arquivo temporário e troca, para não corromper o estado se o processo cair no meio.</summary>
    public void Save(string path)
    {
        UpdatedAt = DateTime.Now;
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Resolve "last" (a mais recente) ou um RunId para o caminho do arquivo de estado.</summary>
    public static string? Find(string runsDir, string runIdOrLast)
    {
        if (!Directory.Exists(runsDir)) return null;
        if (!runIdOrLast.Equals("last", StringComparison.OrdinalIgnoreCase))
        {
            var path = PathFor(runsDir, runIdOrLast);
            return File.Exists(path) ? path : null;
        }
        return Directory.GetFiles(runsDir, "*.json").OrderByDescending(f => f).FirstOrDefault();
    }

    public static IEnumerable<SessionState> List(string runsDir) =>
        Directory.Exists(runsDir)
            ? Directory.GetFiles(runsDir, "*.json").OrderByDescending(f => f).Select(Load)
            : [];
}

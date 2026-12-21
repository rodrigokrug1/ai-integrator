namespace AiIntegrator.Agents;

public interface IAgent
{
    string Name { get; }
    AgentConfig Config { get; }
    /// <param name="attachments">Anexos das mensagens novas (fotos, PDFs, textos), na ordem em que chegaram.</param>
    Task<AgentReply> SendAsync(string message, IReadOnlyList<Attachment> attachments, CancellationToken ct);

    /// <summary>Estado serializado para retomar a sessão depois (null = nada a guardar ainda).</summary>
    string? ExportState();
    void ImportState(string state);

    /// <summary>Notifica o que o agente está fazendo durante a fala (ex.: chamada de ferramenta).</summary>
    Action<string>? OnActivity { get; set; }
}

/// <param name="Usage">Resumo de tokens (ex.: "in 12.345 (cache 10.000) / out 420"), quando disponível.</param>
public sealed record AgentReply(string Text, decimal? CostUsd = null, string? Usage = null);

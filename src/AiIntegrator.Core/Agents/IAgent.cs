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

    /// <summary>
    /// Descarta a sessão atual e começa uma nova na próxima fala. Usado quando a sessão passou do limite
    /// de contexto e não pode mais ser retomada.
    /// </summary>
    /// <returns>false se o agente não tem sessão própria para trocar.</returns>
    bool StartFreshSession() => false;
}

/// <summary>A sessão do agente passou do limite de contexto do modelo ("Prompt is too long").</summary>
public sealed class ContextOverflowException(string agent, string? sessionId)
    : Exception($"{agent}: a sessão passou do limite de contexto do modelo.")
{
    public string Agent { get; } = agent;

    /// <summary>Sessão que estourou (para abrir no terminal, se quiser consultar).</summary>
    public string? SessionId { get; } = sessionId;
}

/// <param name="Usage">Resumo de tokens (ex.: "in 12.345 (cache 10.000) / out 420"), quando disponível.</param>
public sealed record AgentReply(string Text, decimal? CostUsd = null, string? Usage = null);

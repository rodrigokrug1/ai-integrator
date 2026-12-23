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
/// <param name="Failed">O agente respondeu, mas a chamada terminou com erro (ex.: limite de turnos do Claude Code).</param>
/// <param name="Denied">Ações negadas pelas regras de permissão nesta fala (ex.: "Bash: git push origin main").</param>
public sealed record AgentReply(
    string Text, decimal? CostUsd = null, string? Usage = null, bool Failed = false, IReadOnlyList<string>? Denied = null);

/// <summary>Resultado de uma fala de agente, para log e diagnóstico.</summary>
/// <param name="Error">Exceção que impediu a fala (null se o agente respondeu).</param>
/// <param name="NewSession">A sessão anterior estourou o contexto e uma nova foi aberta nesta fala.</param>
public sealed record AgentCallResult(
    string Agent, TimeSpan Elapsed, AgentReply? Reply, Exception? Error, bool NewSession, Exception? Overflow = null);

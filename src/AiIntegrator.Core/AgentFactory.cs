using AiIntegrator.Agents;

namespace AiIntegrator;

/// <summary>Monta os agentes habilitados de um projeto, cada um com o system prompt do seu papel.</summary>
public static class AgentFactory
{
    /// <param name="apiKeyResolver">Resolve a chave de um agente via API (portal ou variável de ambiente).</param>
    public static IReadOnlyList<IAgent> Create(OrchestratorConfig config, Func<AgentConfig, string?> apiKeyResolver)
    {
        var enabled = config.Agents.Where(a => a.Enabled).ToList();
        if (enabled.Count == 0)
            throw new InvalidOperationException("Habilite pelo menos um agente.");

        return enabled.Select(agentConfig => Create(agentConfig, config, enabled, apiKeyResolver)).ToList();
    }

    public static IAgent Create(
        AgentConfig agent, OrchestratorConfig config, IReadOnlyList<AgentConfig> participants,
        Func<AgentConfig, string?> apiKeyResolver)
    {
        var systemPrompt = SystemPromptBuilder.Build(agent, participants, config);
        return agent.Type switch
        {
            "ClaudeCode" => new ClaudeCodeAgent(agent, config.Workspace, systemPrompt),
            "OpenAICompatible" => new OpenAICompatibleAgent(agent, systemPrompt, config.Workspace, apiKeyResolver(agent)),
            _ => throw new InvalidOperationException($"Tipo de agente desconhecido: '{agent.Type}' ({agent.Name}).")
        };
    }

    /// <summary>Chave via variável de ambiente (uso no console).</summary>
    public static string? FromEnvironment(AgentConfig agent) =>
        agent.ApiKeyEnv is { Length: > 0 } name ? Environment.GetEnvironmentVariable(name) : null;
}

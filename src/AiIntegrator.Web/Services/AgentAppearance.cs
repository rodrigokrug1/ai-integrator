namespace AiIntegrator.Web.Services;

/// <summary>Como cada participante aparece no chat: cor, iniciais e rótulo.</summary>
public sealed record Appearance(string Kind, string Color, string Initials, string Label);

public static class AgentAppearance
{
    private static readonly string[] Palette = ["#7c3aed", "#059669", "#db2777", "#0891b2", "#65a30d", "#dc2626"];
    private const string HumanColor = "#2563eb";
    private const string SystemColor = "#64748b";
    private const string ClaudeColor = "#d97706";

    public static Appearance For(string speaker, OrchestratorConfig? project)
    {
        if (speaker == ConversationEngine.OrchestratorName)
            return new Appearance("system", SystemColor, "⚙", "orquestrador");

        if (project is null || speaker == project.HumanName)
            return new Appearance("human", HumanColor, Initials(speaker), "você");

        var index = project.Agents.FindIndex(a => a.Name == speaker);
        if (index < 0) return new Appearance("agent", SystemColor, Initials(speaker), "agente removido");

        var agent = project.Agents[index];
        return new Appearance("agent", ColorFor(agent, index), Initials(agent.Name), Describe(agent));
    }

    public static string ColorFor(AgentConfig agent, int index) =>
        !string.IsNullOrWhiteSpace(agent.Color) ? agent.Color!
        : agent.Type == "ClaudeCode" ? ClaudeColor
        : Palette[index % Palette.Length];

    public static string Describe(AgentConfig agent) => agent.Type switch
    {
        "ClaudeCode" => "Claude Code" + (string.IsNullOrWhiteSpace(agent.ClaudeModel) ? "" : $" · {agent.ClaudeModel}"),
        _ => agent.Model ?? "API"
    };

    public static string Initials(string name)
    {
        var letters = name.Where(char.IsLetterOrDigit).Take(2).ToArray();
        return letters.Length == 0 ? "?" : new string(letters).ToUpperInvariant();
    }
}

using System.Diagnostics;
using System.Text.Json;
using AiIntegrator.Agents;

namespace AiIntegrator.Web.Services;

/// <summary>"Testar conexão" na tela de agentes: uma chamada mínima, sem ferramentas.</summary>
public sealed class AgentTester
{
    public async Task<string> TestAsync(AgentConfig agent, string? apiKey, string workspace, CancellationToken ct)
    {
        try
        {
            return agent.Type switch
            {
                "OpenAICompatible" => await TestApiAsync(agent, apiKey, workspace, ct),
                "ClaudeCode" => await TestClaudeCodeAsync(agent, ct),
                _ => $"Tipo desconhecido: {agent.Type}"
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"❌ {ex.Message}";
        }
    }

    private static async Task<string> TestApiAsync(AgentConfig agent, string? apiKey, string workspace, CancellationToken ct)
    {
        var probe = JsonSerializer.Deserialize<AgentConfig>(JsonSerializer.Serialize(agent))!;
        probe.GitHubTools = null;
        probe.MaxOutputTokens = 400;

        var client = new OpenAICompatibleAgent(probe, "Responda apenas com a palavra: ok", workspace, apiKey);
        var reply = await client.SendAsync("ping", [], ct);
        var cost = reply.CostUsd is { } c ? $" · US$ {c:0.0000}" : "";
        return $"✅ Respondeu \"{reply.Text.Trim()}\" ({reply.Usage}{cost})";
    }

    private static async Task<string> TestClaudeCodeAsync(AgentConfig agent, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(agent.Executable, "--version")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Não foi possível iniciar '{agent.Executable}'.");
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return process.ExitCode == 0
            ? $"✅ Claude Code encontrado: {output.Trim()}. Confirme o login com a assinatura rodando 'claude' uma vez no terminal."
            : $"❌ '{agent.Executable} --version' saiu com código {process.ExitCode}.";
    }
}

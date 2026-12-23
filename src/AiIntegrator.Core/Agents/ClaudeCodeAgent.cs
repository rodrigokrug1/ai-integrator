using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AiIntegrator.Agents;

/// <summary>
/// Chama o Claude Code em modo headless ("claude -p") dentro do workspace.
/// Usa o login da assinatura (crédito mensal do Agent SDK), não uma API key.
/// A sessão é mantida entre as falas com --resume.
/// </summary>
public sealed class ClaudeCodeAgent(AgentConfig config, string workspace, string systemPrompt) : IAgent
{
    private string? _sessionId;

    public string Name => config.Name;
    public AgentConfig Config => config;

    /// <summary>Id da sessão do Claude Code. Também serve para abrir no terminal: claude --resume &lt;id&gt;.</summary>
    public string? SessionId => _sessionId;

    public Action<string>? OnActivity { get; set; }

    public string? ExportState() => _sessionId;
    public void ImportState(string state) => _sessionId = state;

    public bool StartFreshSession()
    {
        _sessionId = null;
        return true;
    }

    // Mensagens do Claude Code quando a conversa não cabe mais no contexto do modelo.
    private static readonly string[] OverflowMarkers =
        ["prompt is too long", "context limit", "context window", "context length"];

    public async Task<AgentReply> SendAsync(string message, IReadOnlyList<Attachment> attachments, CancellationToken ct)
    {
        // O Claude Code lê imagens e PDFs com a ferramenta Read. Os anexos ficam fora do repositório,
        // então a pasta deles entra como diretório extra (--add-dir) e o caminho vai na mensagem.
        if (attachments.Count > 0)
            message += "\n\nArquivos anexados (abra com a ferramenta Read):\n"
                       + string.Join("\n", attachments.Select(a => $"- {a.Name}: {a.Path}"));

        var psi = new ProcessStartInfo
        {
            FileName = config.Executable,
            WorkingDirectory = workspace,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false)
        };

        // Garante que a cobrança vá para a assinatura, e não para uma API key esquecida no ambiente.
        psi.Environment.Remove("ANTHROPIC_API_KEY");
        psi.Environment.Remove("ANTHROPIC_AUTH_TOKEN");

        var args = psi.ArgumentList;
        args.Add("-p");
        args.Add("--output-format"); args.Add("json");
        args.Add("--max-turns"); args.Add(config.MaxTurnsPerCall.ToString());
        args.Add("--permission-mode"); args.Add(config.PermissionMode);
        args.Add("--append-system-prompt"); args.Add(systemPrompt);
        if (!string.IsNullOrWhiteSpace(config.ClaudeModel)) { args.Add("--model"); args.Add(config.ClaudeModel); }
        if (_sessionId is not null) { args.Add("--resume"); args.Add(_sessionId); }
        foreach (var dir in attachments.Select(a => Path.GetDirectoryName(a.Path)).OfType<string>().Distinct())
        {
            args.Add("--add-dir");
            args.Add(dir);
        }
        if (config.AllowedTools.Count > 0) { args.Add("--allowedTools"); args.Add(string.Join(",", config.AllowedTools)); }
        if (config.DisallowedTools.Count > 0) { args.Add("--disallowedTools"); args.Add(string.Join(",", config.DisallowedTools)); }

        OnActivity?.Invoke(_sessionId is null ? "iniciando o Claude Code" : "trabalhando no repositório");
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Não foi possível iniciar '{config.Executable}'.");

        // O prompt vai pelo stdin: evita problemas de aspas e tamanho de linha de comando no Windows.
        await process.StandardInput.WriteAsync(message);
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(config.TimeoutMinutes));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{Name} excedeu {config.TimeoutMinutes} min.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"{Name} não retornou saída (exit {process.ExitCode}). stderr: {stderr}");

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        var previousSession = _sessionId;

        if (root.TryGetProperty("session_id", out var sid))
            _sessionId = sid.GetString();

        var text = root.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";

        // A sessão não cabe mais no contexto. Retomar de novo daria o mesmo erro (e o /compact também
        // precisa carregar a sessão inteira), então quem chamou decide abrir uma sessão nova.
        // A checagem pede texto curto para não confundir com uma resposta que só fala do assunto.
        if (text.Length < 300 && OverflowMarkers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)))
            throw new ContextOverflowException(Name, previousSession ?? _sessionId);
        decimal? cost = root.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number
            ? c.GetDecimal() : null;

        var isError = root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
        if (isError)
        {
            var subtype = root.TryGetProperty("subtype", out var st) ? st.GetString() : "erro";
            text = $"(Claude Code terminou com '{subtype}') {text}".Trim();
        }

        return new AgentReply(text, cost, Failed: isError, Denied: Denials(root));
    }

    /// <summary>Lê "permission_denials" do resultado: o que as regras de permissão bloquearam nesta fala.</summary>
    private static List<string> Denials(JsonElement root)
    {
        var denied = new List<string>();
        if (!root.TryGetProperty("permission_denials", out var list) || list.ValueKind != JsonValueKind.Array)
            return denied;

        foreach (var item in list.EnumerateArray())
        {
            var tool = item.TryGetProperty("tool_name", out var t) ? t.GetString() ?? "?" : "?";
            var detail = "";
            if (item.TryGetProperty("tool_input", out var input) && input.ValueKind == JsonValueKind.Object)
            {
                detail = input.TryGetProperty("command", out var cmd) ? cmd.GetString() ?? ""
                    : input.TryGetProperty("file_path", out var file) ? file.GetString() ?? ""
                    : input.GetRawText();
            }
            denied.Add(detail.Length > 0 ? $"{tool}: {detail}" : tool);
        }
        return denied;
    }
}

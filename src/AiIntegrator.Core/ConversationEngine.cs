using System.Diagnostics;
using System.Text;
using AiIntegrator.Agents;

namespace AiIntegrator;

/// <summary>
/// O canal da conversa, sem interface: guarda as mensagens, decide quem fala, chama os agentes,
/// salva o estado após cada fala e avisa por eventos. Usado pelo console e pelo portal.
/// </summary>
public sealed class ConversationEngine
{
    public const string OrchestratorName = "Orquestrador";

    private readonly object _sync = new();
    private readonly TranscriptFile _transcript;
    private readonly string _statePath;

    public OrchestratorConfig Config { get; }
    public IReadOnlyList<IAgent> Agents { get; }
    public SessionState State { get; }
    public string TranscriptPath => _transcript.FilePath;

    /// <summary>Nova mensagem no canal (pode vir de qualquer thread).</summary>
    public event Action<TurnMessage>? MessageAdded;

    /// <summary>O que um agente está fazendo (null = terminou a fala).</summary>
    public event Action<string, string?>? AgentActivity;

    /// <summary>Cada chamada a um agente terminou, com sucesso ou erro (tempo, custo, exceção).</summary>
    public event Action<AgentCallResult>? AgentCalled;

    public ConversationEngine(OrchestratorConfig config, IReadOnlyList<IAgent> agents, SessionState state, string runsDir)
    {
        Config = config;
        Agents = agents;
        State = state;
        _transcript = new TranscriptFile(runsDir, state.RunId);
        _statePath = SessionState.PathFor(runsDir, state.RunId);

        foreach (var agent in agents)
        {
            State.LastSeen.TryAdd(agent.Name, 0);
            State.Costs.TryAdd(agent.Name, 0m);
            agent.OnActivity = activity => AgentActivity?.Invoke(agent.Name, activity);
            if (State.AgentStates.TryGetValue(agent.Name, out var saved) && saved is not null)
                agent.ImportState(saved);
        }
        if (State.NextAgentIndex >= agents.Count) State.NextAgentIndex = 0;
    }

    public TurnMessage[] SnapshotMessages()
    {
        lock (_sync) return [.. State.Messages];
    }

    /// <summary>Abre a sessão: nova (missão + contexto do repositório) ou retomada (contexto atualizado).</summary>
    public async Task BeginAsync(string? mission, CancellationToken ct)
    {
        var context = await BuildStartupContextAsync(ct);
        if (State.Messages.Count > 0)
        {
            State.Finished = false;
            AddSystemMessage("Sessão retomada. O repositório pode ter mudado desde a última fala (PRs mergeados, issues novas)."
                             + (context.Length > 0 ? "\n\n" + context : ""));
            return;
        }

        Add(new TurnMessage(Config.HumanName, mission ?? ""));
        if (context.Length > 0) AddSystemMessage(context);
    }

    /// <summary>Lê de novo issues, PRs e status (configurados em StartupContext) e põe no canal.</summary>
    public async Task AddRepositoryContextAsync(CancellationToken ct)
    {
        var context = await BuildStartupContextAsync(ct);
        if (context.Length > 0) AddSystemMessage(context);
    }

    public void Save() => Persist();

    public void AddHumanMessage(string text, List<Attachment>? attachments = null)
    {
        State.Finished = false;
        Add(new TurnMessage(Config.HumanName, text.Trim())
        {
            Attachments = attachments is { Count: > 0 } ? attachments : null
        });
    }

    public void AddSystemMessage(string text) => Add(new TurnMessage(OrchestratorName, text));

    /// <summary>
    /// Completa a rodada atual: cada agente com mensagens novas fala, na ordem configurada.
    /// </summary>
    /// <returns>true quando todos sinalizaram o StopToken em sequência (consenso).</returns>
    public async Task<bool> RunRoundAsync(CancellationToken ct)
    {
        for (; State.NextAgentIndex < Agents.Count; State.NextAgentIndex++)
        {
            ct.ThrowIfCancellationRequested();
            if (await TakeTurnAsync(Agents[State.NextAgentIndex], ct))
            {
                State.NextAgentIndex++;
                return true;
            }
        }

        State.Round++;
        State.NextAgentIndex = 0;
        Persist();
        return false;
    }

    /// <summary>Só os agentes citados (@Nome) falam, na ordem configurada, sem mexer na rodada.</summary>
    public async Task RunOnlyAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        foreach (var agent in Agents.Where(a => names.Contains(a.Name, StringComparer.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();
            await TakeTurnAsync(agent, ct);
        }
    }

    public int MessageCount
    {
        get { lock (_sync) return State.Messages.Count; }
    }

    /// <summary>
    /// Agentes a quem outra IA pediu algo a partir de <paramref name="sinceIndex"/> e que ainda não
    /// falaram depois do pedido. Pedido = linha começando com "Nome:" (com ou sem negrito/lista) ou "@Nome".
    /// </summary>
    public IReadOnlyCollection<string> PendingHandoffs(int sinceIndex)
    {
        lock (_sync)
        {
            var messages = State.Messages;
            var pending = new List<string>();
            foreach (var agent in Agents)
            {
                var lastAsked = -1;
                var lastSpoke = -1;
                for (var i = 0; i < messages.Count; i++)
                {
                    var m = messages[i];
                    if (m.Speaker == agent.Name) lastSpoke = i;
                    else if (i >= sinceIndex && IsAgent(m.Speaker) && AddressedTo(m.Text, agent.Name)) lastAsked = i;
                }
                if (lastAsked > lastSpoke) pending.Add(agent.Name);
            }
            return pending;
        }
    }

    private bool IsAgent(string speaker) => Agents.Any(a => a.Name == speaker);

    private static bool AddressedTo(string text, string name)
    {
        var escaped = System.Text.RegularExpressions.Regex.Escape(name);
        return System.Text.RegularExpressions.Regex.IsMatch(
            text,
            $@"(^|\s)@{escaped}\b|^[\s>*_\-]*{escaped}[\s*_]*[:,]",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);
    }

    /// <summary>Nomes de agentes citados com @Nome no texto.</summary>
    public IReadOnlyCollection<string> FindMentions(string text) =>
        Agents.Where(a => System.Text.RegularExpressions.Regex.IsMatch(
                text, $@"(^|\s)@{System.Text.RegularExpressions.Regex.Escape(a.Name)}\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(a => a.Name)
            .ToList();

    private async Task<bool> TakeTurnAsync(IAgent agent, CancellationToken ct)
    {
        List<TurnMessage> pending;
        lock (_sync)
            pending = State.Messages.Skip(State.LastSeen[agent.Name]).Where(m => m.Speaker != agent.Name).ToList();
        if (pending.Count == 0) return false;

        AgentActivity?.Invoke(agent.Name, "pensando");
        AgentReply reply;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Exception? overflowError = null;
        try
        {
            var attachments = pending.SelectMany(m => m.Attachments ?? []).ToList();
            try
            {
                reply = await agent.SendAsync(Format(pending), attachments, ct);
            }
            catch (ContextOverflowException overflow) when (agent.StartFreshSession())
            {
                overflowError = overflow;
                // Sessão nova, com o histórico recente do chat no lugar da memória perdida.
                AddSystemMessage(
                    $"A sessão de {agent.Name} passou do limite de contexto do modelo e não pode mais ser retomada. " +
                    $"Abri uma sessão nova, com o histórico recente deste chat." +
                    (overflow.SessionId is { } old ? $" A anterior continua salva (claude --resume {old})." : ""));
                AgentActivity?.Invoke(agent.Name, "abrindo sessão nova");
                reply = await agent.SendAsync(Recap(agent.Name) + Format(pending), attachments, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AgentCalled?.Invoke(new AgentCallResult(agent.Name, watch.Elapsed, null, ex, overflowError is not null, overflowError));
            AddSystemMessage($"Falha ao chamar {agent.Name}: {ex.Message}");
            State.LastSeen[agent.Name] = State.Messages.Count;
            return false;
        }
        finally
        {
            AgentActivity?.Invoke(agent.Name, null);
        }

        AgentCalled?.Invoke(new AgentCallResult(agent.Name, watch.Elapsed, reply, null, overflowError is not null, overflowError));
        State.Costs[agent.Name] += reply.CostUsd ?? 0;
        State.AgentStates[agent.Name] = agent.ExportState();
        Add(new TurnMessage(agent.Name, reply.Text) { CostUsd = reply.CostUsd, Usage = reply.Usage });
        State.LastSeen[agent.Name] = State.Messages.Count;

        if (Config.AttachGitDiffStat && agent.Config.Type == "ClaudeCode")
        {
            var diff = await GitDiffStatAsync(ct);
            if (diff.Length > 0)
                AddSystemMessage($"Alterações locais ainda não commitadas (git diff --stat):\n```\n{diff}\n```");
        }

        State.ConsecutiveStops = reply.Text.Contains(Config.StopToken, StringComparison.OrdinalIgnoreCase)
            ? State.ConsecutiveStops + 1 : 0;
        return State.ConsecutiveStops >= Agents.Count;
    }

    /// <summary>Registra o motivo do encerramento e o custo acumulado por agente.</summary>
    public void Finish(string reason)
    {
        var lines = Agents.Select(a => a.Config.Type == "ClaudeCode"
            ? $"- {a.Name}: US$ {State.Costs[a.Name]:0.0000} (crédito do Agent SDK)"
            : $"- {a.Name}: US$ {State.Costs[a.Name]:0.0000}" + (a.Config.Pricing is null ? " (sem 'Pricing' configurado)" : ""));
        State.Finished = true;
        AddSystemMessage($"{reason}\n\nCusto acumulado da sessão:\n{string.Join("\n", lines)}");
    }

    private void Add(TurnMessage message)
    {
        lock (_sync)
        {
            State.Messages.Add(message);
            _transcript.Append(message);
            Persist();
        }
        MessageAdded?.Invoke(message);
    }

    private void Persist()
    {
        lock (_sync) State.Save(_statePath);
    }

    /// <summary>Tamanho máximo do resumo enviado ao abrir uma sessão nova (caracteres).</summary>
    private const int RecapMaxChars = 40_000;
    private const int RecapMaxCharsPerMessage = 4_000;

    /// <summary>
    /// Histórico que o agente já tinha visto, das falas mais recentes para trás, até <see cref="RecapMaxChars"/>.
    /// Falas longas são cortadas no meio, para manter começo e fim.
    /// </summary>
    private string Recap(string agentName)
    {
        List<TurnMessage> seen;
        lock (_sync)
            seen = State.Messages.Take(State.LastSeen.GetValueOrDefault(agentName)).ToList();
        if (seen.Count == 0) return "";

        var kept = new List<TurnMessage>();
        var total = 0;
        for (var i = seen.Count - 1; i >= 0; i--)
        {
            var m = seen[i];
            var text = m.Text.Length <= RecapMaxCharsPerMessage
                ? m.Text
                : m.Text[..(RecapMaxCharsPerMessage / 2)] + "\n[...trecho omitido...]\n" + m.Text[^(RecapMaxCharsPerMessage / 2)..];
            if (total + text.Length > RecapMaxChars && kept.Count > 0) break;
            total += text.Length;
            kept.Insert(0, m with { Text = text });
        }

        var omitted = seen.Count - kept.Count;
        return "[Orquestrador]:\nEsta é uma sessão nova: a anterior passou do limite de contexto. " +
               "Abaixo está o histórico recente deste chat" +
               (omitted > 0 ? $" ({omitted} falas mais antigas omitidas)" : "") +
               ". O que já foi feito no repositório continua lá; confira com git status e git log se precisar.\n\n" +
               "=== Histórico ===\n\n" + Format(kept) + "\n\n=== Mensagens novas ===\n\n";
    }

    private static string Format(IEnumerable<TurnMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
        {
            sb.AppendLine($"[{m.Speaker}]:").AppendLine(m.Text);
            if (m.Attachments is { Count: > 0 } files)
                sb.AppendLine($"(anexos: {string.Join(", ", files.Select(f => f.Name))})");
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Lê issues, PRs e status dos repositórios para que todos comecem do mesmo ponto.</summary>
    private async Task<string> BuildStartupContextAsync(CancellationToken ct)
    {
        if (Config.StartupContext.Count == 0) return "";

        var sb = new StringBuilder("Contexto do repositório (lido automaticamente):\n");
        foreach (var item in Config.StartupContext)
        {
            string content;
            if (item.File is not null)
            {
                var path = Path.Combine(Config.Workspace, item.File);
                content = File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : "(arquivo não existe ainda)";
            }
            else if (item.Command is not null)
            {
                var (exitCode, output) = await RunProcessAsync(item.Command, item.Args ?? "", ct);
                content = exitCode == 0 ? output : $"(falha ao executar '{item.Command} {item.Args}': {output})";
            }
            else continue;

            content = string.IsNullOrWhiteSpace(content) ? "(vazio)" : content.Trim();
            if (content.Length > Config.StartupContextMaxChars)
                content = content[..Config.StartupContextMaxChars] + "\n(…truncado)";

            sb.AppendLine($"\n### {item.Title}\n```\n{content}\n```");
        }
        return sb.ToString().TrimEnd();
    }

    private async Task<string> GitDiffStatAsync(CancellationToken ct)
    {
        var repos = Config.GitRepos.Count > 0 ? Config.GitRepos : [""];
        var sb = new StringBuilder();
        foreach (var repo in repos)
        {
            var args = repo.Length > 0 ? $"-C \"{repo}\" diff --stat HEAD" : "diff --stat HEAD";
            var (exitCode, output) = await RunProcessAsync("git", args, ct);
            if (exitCode != 0 || string.IsNullOrWhiteSpace(output)) continue;
            if (repo.Length > 0) sb.AppendLine($"[{repo}]");
            sb.AppendLine(output.TrimEnd());
        }
        return sb.ToString().Trim();
    }

    private async Task<(int ExitCode, string Output)> RunProcessAsync(string fileName, string arguments, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                WorkingDirectory = Config.Workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p is null) return (-1, "processo não iniciou");
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, p.ExitCode == 0 ? await stdout : await stderr);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (-1, ex.Message);
        }
    }
}

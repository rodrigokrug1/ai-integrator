namespace AiIntegrator.Web.Services;

/// <summary>
/// Os chats do projeto ativo. Cada chat é um assunto, com todas as IAs do projeto dentro dele
/// e com memória própria: sessão própria do Claude Code e histórico próprio de cada modelo via API.
/// As falas rodam em segundo plano no servidor, uma rodada por vez (no máximo um chat com agentes
/// trabalhando), para que dois Claude Code não mexam no mesmo repositório ao mesmo tempo.
/// </summary>
public sealed class ChatManager(PortalStore store, ILogger<ChatManager> logger)
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ConversationEngine> _open = new();
    private readonly Dictionary<string, AgentStatus> _activity = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ChatSummary>? _summaries;
    private CancellationTokenSource? _cts;

    /// <summary>Chat em que os agentes estão falando agora (null = nenhum).</summary>
    public string? RunningChatId { get; private set; }

    /// <summary>Algo mudou: mensagem nova, agente começou/terminou, chat criado/renomeado/excluído.</summary>
    public event Action? Changed;

    /// <summary>Uma IA falou no chat que está rodando (para o contador de não lidas no título da aba).</summary>
    public event Action<string>? AgentReplied;

    /// <summary>A rodada terminou e o chat espera por você. Base das notificações do navegador.</summary>
    public event Action<RoundNotice>? RoundEnded;

    /// <param name="Speakers">Quem falou na rodada, na ordem.</param>
    /// <param name="Preview">Início da última fala de uma IA (ou do orquestrador, se nenhuma IA falou).</param>
    /// <param name="Problem">A rodada terminou com erro ou foi interrompida.</param>
    public sealed record RoundNotice(string ChatId, string ChatTitle, IReadOnlyList<string> Speakers, string Preview, bool Problem);

    private readonly List<string> _roundSpeakers = [];
    private TurnMessage? _roundLastAgent;
    private TurnMessage? _roundLastSystem;

    public sealed record AgentStatus(string Text, DateTime Since);
    public sealed record ChatSummary(string Id, string Title, DateTime UpdatedAt, int Messages, decimal Cost);

    public OrchestratorConfig? Project => store.ActiveProjectId is { } id ? store.Get(id) : null;

    public IReadOnlyDictionary<string, AgentStatus> Activity
    {
        get { lock (_activity) return new Dictionary<string, AgentStatus>(_activity, StringComparer.OrdinalIgnoreCase); }
    }

    public IReadOnlyList<ChatSummary> ListChats()
    {
        lock (_sync)
        {
            _summaries ??= LoadSummaries();
            return _summaries.Values.OrderByDescending(c => c.UpdatedAt).ToList();
        }
    }

    /// <summary>Abre (ou devolve o já aberto) o chat, com os agentes e a memória de cada um.</summary>
    public ConversationEngine Open(string chatId)
    {
        lock (_sync)
        {
            if (_open.TryGetValue(chatId, out var engine)) return engine;

            var project = RequireProject();
            var path = SessionState.Find(store.RunsDir(project), chatId)
                       ?? throw new InvalidOperationException("Chat não encontrado.");
            return Attach(project, SessionState.Load(path));
        }
    }

    /// <summary>Cria o chat a partir da primeira mensagem. O título vem dela.</summary>
    public string StartChat(string text, IReadOnlyList<UploadedFile>? files = null)
    {
        EnsureIdle();
        ConversationEngine engine;
        var title = text.Length > 0 ? text : files?.FirstOrDefault()?.Name ?? "Novo chat";
        lock (_sync)
        {
            engine = Attach(RequireProject(), SessionState.NewChat(title));
            engine.Save();
        }
        engine.AddHumanMessage(text, SaveAttachments(engine.State.RunId, files));
        var mentions = engine.FindMentions(text);
        RunInBackground(engine, async ct =>
        {
            await engine.AddRepositoryContextAsync(ct);
            await Answer(engine, mentions, ct);
        });
        return engine.State.RunId;
    }

    /// <summary>Sua mensagem entra no chat. Com @Nome, só os citados respondem; sem menção, a rodada segue.</summary>
    public void Send(string chatId, string text, IReadOnlyList<UploadedFile>? files = null)
    {
        EnsureIdle();
        var engine = Open(chatId);
        engine.AddHumanMessage(text, SaveAttachments(chatId, files));
        var mentions = engine.FindMentions(text);
        RunInBackground(engine, ct => Answer(engine, mentions, ct));
    }

    public void Continue(string chatId)
    {
        EnsureIdle();
        var engine = Open(chatId);
        RunInBackground(engine, async ct =>
        {
            var since = engine.MessageCount;
            if (!await RunRoundsAsync(engine, ct)) await HandOffAsync(engine, since, ct);
        });
    }

    /// <summary>Lê de novo issues, PRs e status do repositório e coloca no chat.</summary>
    public void RefreshContext(string chatId)
    {
        EnsureIdle();
        var engine = Open(chatId);
        RunInBackground(engine, engine.AddRepositoryContextAsync);
    }

    public void Stop() => _cts?.Cancel();

    public void Rename(string chatId, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        var engine = Open(chatId);
        engine.State.Title = title.Trim();
        engine.Save();
        UpdateSummary(engine);
        Notify();
    }

    /// <summary>Apaga o chat e a transcrição. A sessão do Claude Code continua no histórico do próprio Claude Code.</summary>
    public void Delete(string chatId)
    {
        if (RunningChatId == chatId) throw new InvalidOperationException("Pare a rodada antes de excluir o chat.");
        var project = RequireProject();
        lock (_sync)
        {
            if (_open.Remove(chatId, out var engine)) Detach(engine);
            _summaries?.Remove(chatId);
        }
        var runsDir = store.RunsDir(project);
        foreach (var file in new[] { $"{chatId}.json", $"{chatId}.md", $"{chatId}.json.tmp" })
        {
            var path = Path.Combine(runsDir, file);
            if (File.Exists(path)) File.Delete(path);
        }
        var attachments = AttachmentsDir(chatId);
        if (Directory.Exists(attachments)) Directory.Delete(attachments, recursive: true);
        Notify();
    }

    /// <summary>Troca o projeto da lateral. Bloqueado enquanto há agentes trabalhando.</summary>
    public void SwitchProject(string projectId)
    {
        if (RunningChatId is not null) throw new InvalidOperationException("Pare a rodada antes de trocar de projeto.");
        if (store.Get(projectId) is null) throw new InvalidOperationException("Projeto não encontrado.");
        store.ActiveProjectId = projectId;
        lock (_sync)
        {
            foreach (var engine in _open.Values) Detach(engine);
            _open.Clear();
            _summaries = null;
        }
        Notify();
    }

    /// <summary>Depois de mudar a configuração: os chats parados reabrem com os agentes novos.</summary>
    public void ReloadProject()
    {
        lock (_sync)
        {
            foreach (var id in _open.Keys.Where(id => id != RunningChatId).ToList())
            {
                Detach(_open[id]);
                _open.Remove(id);
            }
            _summaries = null;
        }
        Notify();
    }

    /// <summary>Pasta dos anexos do chat: runs/&lt;projeto&gt;/&lt;chat&gt;.anexos.</summary>
    public string AttachmentsDir(string chatId) =>
        Path.Combine(store.RunsDir(RequireProject()), $"{chatId}.anexos");

    /// <summary>Caminho de um anexo pelo nome, sem permitir sair da pasta do chat.</summary>
    public string? AttachmentPath(string chatId, string fileName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(chatId, "^[0-9-]+$")) return null;
        var path = Path.Combine(AttachmentsDir(chatId), Path.GetFileName(fileName));
        return File.Exists(path) ? path : null;
    }

    private List<Attachment>? SaveAttachments(string chatId, IReadOnlyList<UploadedFile>? files)
    {
        if (files is not { Count: > 0 }) return null;

        var dir = AttachmentsDir(chatId);
        Directory.CreateDirectory(dir);
        var saved = new List<Attachment>();
        foreach (var file in files)
        {
            var safeName = string.Concat(Path.GetFileName(file.Name).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var path = Path.Combine(dir, safeName);
            for (var n = 2; File.Exists(path); n++)
                path = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(safeName)} ({n}){Path.GetExtension(safeName)}");

            File.WriteAllBytes(path, file.Content);
            saved.Add(new Attachment(Path.GetFileName(path), path, file.ContentType, file.Content.LongLength));
        }
        return saved;
    }

    private ConversationEngine Attach(OrchestratorConfig project, SessionState state)
    {
        if (!Directory.Exists(project.Workspace))
            throw new InvalidOperationException($"Pasta do projeto não encontrada: {project.Workspace}");

        project.ProjectContext = store.Context(project);
        var engine = new ConversationEngine(project, AgentFactory.Create(project, store.ResolveApiKey), state, store.RunsDir(project));
        engine.MessageAdded += message => OnMessage(engine, message);
        engine.AgentActivity += OnActivity;
        engine.AgentCalled += call => LogCall(engine, call);
        _open[state.RunId] = engine;
        UpdateSummary(engine);
        return engine;
    }

    private void Detach(ConversationEngine engine) => engine.AgentActivity -= OnActivity;

    private OrchestratorConfig RequireProject() =>
        Project ?? throw new InvalidOperationException("Nenhum projeto configurado. Crie um em Configurações.");

    private void EnsureIdle()
    {
        if (RunningChatId is { } running)
        {
            var title = ListChats().FirstOrDefault(c => c.Id == running)?.Title ?? running;
            throw new InvalidOperationException($"Os agentes ainda estão trabalhando no chat \"{title}\". Aguarde ou pare a rodada.");
        }
    }

    /// <summary>
    /// Responde à sua mensagem: os citados (@Nome) ou a rodada. Depois, enquanto uma IA pedir algo
    /// a outra ("Nome:" ou "@Nome"), passa a vez para a citada, até MaxHandoffs trocas.
    /// </summary>
    private static async Task Answer(ConversationEngine engine, IReadOnlyCollection<string> mentions, CancellationToken ct)
    {
        var since = engine.MessageCount;
        if (mentions.Count > 0) await engine.RunOnlyAsync(mentions, ct);
        else if (await RunRoundsAsync(engine, ct)) return;

        await HandOffAsync(engine, since, ct);
    }

    private static async Task HandOffAsync(ConversationEngine engine, int since, CancellationToken ct)
    {
        for (var i = 0; i < engine.Config.MaxHandoffs; i++)
        {
            var next = engine.PendingHandoffs(since);
            if (next.Count == 0) return;
            since = engine.MessageCount;
            await engine.RunOnlyAsync(next, ct);
        }

        if (engine.PendingHandoffs(since).Count > 0)
            engine.AddSystemMessage(
                $"Pausa: {engine.Config.MaxHandoffs} trocas automáticas entre as IAs nesta mensagem. " +
                "Responda ou clique em \"Mais uma rodada\" para continuar.");
    }

    /// <summary>Uma rodada por mensagem (padrão) ou, sem pausa, até MaxRounds ou até o consenso.</summary>
    /// <returns>true se houve consenso (todos sinalizaram o StopToken).</returns>
    private static async Task<bool> RunRoundsAsync(ConversationEngine engine, CancellationToken ct)
    {
        var rounds = engine.Config.PauseEachRound ? 1 : engine.Config.MaxRounds;
        for (var i = 0; i < rounds; i++)
        {
            if (!await engine.RunRoundAsync(ct)) continue;
            engine.Finish($"Consenso: todos sinalizaram {engine.Config.StopToken}.");
            return true;
        }
        return false;
    }

    private void RunInBackground(ConversationEngine engine, Func<CancellationToken, Task> work)
    {
        CancellationTokenSource cts;
        lock (_sync)
        {
            EnsureIdle();
            RunningChatId = engine.State.RunId;
            _cts = cts = new CancellationTokenSource();
            _roundSpeakers.Clear();
            _roundLastAgent = null;
            _roundLastSystem = null;
        }
        Notify();
        var started = System.Diagnostics.Stopwatch.StartNew();
        logger.LogInformation("[{Chat}] rodada iniciada", engine.State.DisplayTitle);

        _ = Task.Run(async () =>
        {
            var failed = false;
            try
            {
                await work(cts.Token);
            }
            catch (OperationCanceledException)
            {
                failed = true;
                logger.LogWarning("[{Chat}] rodada interrompida por você", engine.State.DisplayTitle);
                engine.AddSystemMessage("Rodada interrompida por você. O estado foi salvo.");
            }
            catch (Exception ex)
            {
                failed = true;
                logger.LogError(ex, "[{Chat}] falha na rodada (chat {ChatId})", engine.State.DisplayTitle, engine.State.RunId);
                engine.AddSystemMessage($"Erro na rodada: {ex.Message}");
            }
            finally
            {
                var notice = BuildNotice(engine, failed);
                logger.LogInformation("[{Chat}] rodada terminou em {Seconds:0}s. Falaram: {Speakers}",
                    engine.State.DisplayTitle, started.Elapsed.TotalSeconds,
                    notice.Speakers.Count > 0 ? string.Join(", ", notice.Speakers) : "ninguém");
                lock (_sync)
                {
                    RunningChatId = null;
                    _cts = null;
                }
                lock (_activity) _activity.Clear();
                cts.Dispose();
                Notify();
                RoundEnded?.Invoke(notice);
            }
        });
    }

    private Dictionary<string, ChatSummary> LoadSummaries()
    {
        var project = Project;
        if (project is null) return [];
        return SessionState.List(store.RunsDir(project))
            .Where(s => s.Messages.Count > 0)
            .ToDictionary(s => s.RunId, Summarize);
    }

    private void OnMessage(ConversationEngine engine, TurnMessage message)
    {
        UpdateSummary(engine);
        var replied = false;
        lock (_sync)
        {
            if (engine.State.RunId == RunningChatId)
            {
                if (message.Speaker == ConversationEngine.OrchestratorName) _roundLastSystem = message;
                else if (message.Speaker != engine.Config.HumanName)
                {
                    _roundLastAgent = message;
                    if (!_roundSpeakers.Contains(message.Speaker)) _roundSpeakers.Add(message.Speaker);
                    replied = true;
                }
            }
        }
        Notify();
        if (replied) AgentReplied?.Invoke(engine.State.RunId);
    }

    /// <summary>Uma linha por fala de agente; erros com a exceção completa (stack e stderr do Claude Code).</summary>
    private void LogCall(ConversationEngine engine, Agents.AgentCallResult call)
    {
        var chat = engine.State.DisplayTitle;
        var seconds = call.Elapsed.TotalSeconds;

        if (call.Overflow is Agents.ContextOverflowException overflow)
            logger.LogWarning("[{Chat}] {Agent}: a sessão {Session} passou do limite de contexto. Abri uma sessão nova com o histórico recente.",
                chat, call.Agent, overflow.SessionId ?? "?");

        if (call.Error is { } error)
        {
            logger.LogError(error, "[{Chat}] {Agent} falhou depois de {Seconds:0}s", chat, call.Agent, seconds);
            return;
        }

        var reply = call.Reply!;
        if (reply.Denied is { Count: > 0 } denied)
            logger.LogWarning("[{Chat}] {Agent} teve {Count} ação(ões) negada(s) pelas regras de permissão:{Lines}",
                chat, call.Agent, denied.Count, string.Concat(denied.Distinct().Select(d => "\n    - " + Shorten(d, 300))));
        var cost = reply.CostUsd is { } c ? $"US$ {c:0.0000}" : "custo n/d";
        var usage = string.IsNullOrWhiteSpace(reply.Usage) ? "" : $" · {reply.Usage}";
        if (reply.Failed)
            logger.LogWarning("[{Chat}] {Agent} terminou com erro em {Seconds:0}s · {Cost}{Usage}: {Text}",
                chat, call.Agent, seconds, cost, usage, Shorten(reply.Text, 500));
        else
            logger.LogInformation("[{Chat}] {Agent} respondeu em {Seconds:0}s · {Cost}{Usage} · {Chars} caracteres",
                chat, call.Agent, seconds, cost, usage, reply.Text.Length);
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max] + "...";

    private RoundNotice BuildNotice(ConversationEngine engine, bool failed)
    {
        lock (_sync)
        {
            var last = _roundLastAgent ?? _roundLastSystem;
            var preview = last?.Text ?? "";
            preview = System.Text.RegularExpressions.Regex.Replace(preview, @"(?m)^\s*(#+|>|[-*]|\d+\.)\s+|[`*_]", "");
            preview = System.Text.RegularExpressions.Regex.Replace(preview, @"\s+", " ").Trim();
            if (preview.Length > 160) preview = preview[..157].TrimEnd() + "...";
            return new RoundNotice(engine.State.RunId, engine.State.DisplayTitle, _roundSpeakers.ToList(), preview, failed);
        }
    }

    private void UpdateSummary(ConversationEngine engine)
    {
        lock (_sync)
        {
            _summaries ??= LoadSummaries();
            _summaries[engine.State.RunId] = Summarize(engine.State);
        }
    }

    private static ChatSummary Summarize(SessionState s) =>
        new(s.RunId, s.DisplayTitle, s.UpdatedAt == default ? s.StartedAt : s.UpdatedAt, s.Messages.Count, s.Costs.Values.Sum());

    private void OnActivity(string agent, string? activity)
    {
        if (activity is not null) logger.LogDebug("{Agent}: {Activity}", agent, activity);
        lock (_activity)
        {
            if (activity is null) _activity.Remove(agent);
            else if (_activity.TryGetValue(agent, out var current)) _activity[agent] = current with { Text = activity };
            else _activity[agent] = new AgentStatus(activity, DateTime.Now);
        }
        Notify();
    }

    private void Notify() => Changed?.Invoke();
}

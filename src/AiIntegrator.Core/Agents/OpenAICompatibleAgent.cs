#pragma warning disable OPENAI001 // ReasoningEffortLevel pode estar marcado como experimental em algumas versões do SDK
using System.ClientModel;
using System.Text.Json;
using AiIntegrator.Tools;
using OpenAI;
using OpenAI.Chat;

namespace AiIntegrator.Agents;

/// <summary>
/// Qualquer modelo com API no formato OpenAI Chat Completions:
/// Muse (Meta), GPT, Gemini (endpoint compatível), Ollama, LM Studio...
/// Mantém o próprio histórico, já que a API não guarda estado.
/// Com GitHubTools habilitado, o modelo pode chamar ferramentas do GitHub (tool calling) durante a fala.
/// </summary>
public sealed class OpenAICompatibleAgent : IAgent
{
    private readonly ChatClient _client;
    private readonly ChatCompletionOptions _options;
    /// <summary>Mesmas opções, sem ferramentas: usadas para a resposta final quando o limite de chamadas é atingido.
    /// Alguns provedores (Meta) só aceitam tool_choice "auto", então não dá para mandar "none".</summary>
    private readonly ChatCompletionOptions _finalOptions;
    private readonly GitHubToolset? _tools;
    private readonly List<ChatMessage> _history;
    /// <summary>Cópia simples do histórico (sem o system prompt) para salvar e retomar a sessão.</summary>
    private readonly List<string[]> _log = [];

    public string Name => Config.Name;
    public AgentConfig Config { get; }

    public Action<string>? OnActivity { get; set; }

    /// <param name="apiKey">Chave já resolvida (portal ou variável de ambiente).</param>
    public OpenAICompatibleAgent(AgentConfig config, string systemPrompt, string workspace, string? apiKey)
    {
        Config = config;

        var model = config.Model ?? throw new InvalidOperationException($"{config.Name}: 'Model' não configurado.");
        var endpoint = config.Endpoint ?? throw new InvalidOperationException($"{config.Name}: 'Endpoint' não configurado.");
        var key = string.IsNullOrWhiteSpace(apiKey)
            ? throw new InvalidOperationException(
                $"{config.Name}: chave da API não encontrada. Cadastre no portal ou defina a variável '{config.ApiKeyEnv}'.")
            : apiKey;

        _client = new ChatClient(model, new ApiKeyCredential(key), new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
        _options = CreateOptions(config);
        _finalOptions = CreateOptions(config);

        if (config.GitHubTools is { Enabled: true } toolsConfig)
        {
            _tools = new GitHubToolset(toolsConfig, workspace);
            foreach (var tool in _tools.Tools) _options.Tools.Add(tool);
        }

        _history = [new SystemChatMessage(systemPrompt)];
    }

    public async Task<AgentReply> SendAsync(string message, IReadOnlyList<Attachment> attachments, CancellationToken ct)
    {
        var (userMessage, textOnly) = await BuildUserMessageAsync(message, attachments, ct);
        _history.Add(userMessage);
        _log.Add(["user", textOnly]);
        var turnStart = _history.Count;

        var usage = new UsageTotals();
        var actions = new List<string>();
        var toolCalls = 0;
        ChatCompletion completion;
        OnActivity?.Invoke("pensando");

        while (true)
        {
            // Atingido o limite de chamadas, a última chamada vai sem ferramentas: o modelo é obrigado a responder.
            var limitReached = _tools is { MaxCallsPerTurn: > 0 } && toolCalls >= _tools.MaxCallsPerTurn;
            if (limitReached)
                _history.Add(new UserChatMessage(
                    "[Orquestrador]: limite de consultas desta fala atingido. Responda agora com o que já tem."));

            completion = await _client.CompleteChatAsync(_history, limitReached ? _finalOptions : _options, ct);
            usage.Add(completion.Usage);

            if (_tools is null || limitReached || completion.ToolCalls.Count == 0) break;

            _history.Add(new AssistantChatMessage(completion));
            foreach (var call in completion.ToolCalls)
            {
                toolCalls++;
                OnActivity?.Invoke($"🔧 {call.FunctionName} {call.FunctionArguments}");

                var (result, action) = await _tools.ExecuteAsync(call.FunctionName, call.FunctionArguments, ct);
                if (action is not null) actions.Add(action);
                _history.Add(new ToolChatMessage(call.Id, result));
            }
        }

        var text = string.Concat(completion.Content
            .Where(p => p.Kind == ChatMessageContentPartKind.Text)
            .Select(p => p.Text));

        if (completion.FinishReason == ChatFinishReason.Length)
            text += "\n\n_(resposta cortada pelo limite de tokens de saída)_";
        if (actions.Count > 0)
            text += $"\n\n_Ações no GitHub: {string.Join("; ", actions)}._";

        // Descarta as chamadas e resultados de ferramentas (diffs, issues) do histórico:
        // eles custariam tokens de entrada em todas as falas seguintes. O modelo pode consultar de novo.
        _history.RemoveRange(turnStart, _history.Count - turnStart);
        // Imagens e PDFs também saem do histórico depois desta fala (fica só a menção), pelo mesmo motivo.
        if (attachments.Count > 0) _history[turnStart - 1] = new UserChatMessage(textOnly);
        _history.Add(new AssistantChatMessage(text));
        _log.Add(["assistant", text]);

        var (cost, summary) = usage.Calculate(Config.Pricing, toolCalls);
        return new AgentReply(text, cost, summary);
    }

    private const int MaxInlineTextChars = 60_000;

    /// <summary>
    /// Texto + anexos: imagens e PDFs como partes da mensagem (modelos multimodais), arquivos de texto
    /// embutidos no texto. Devolve também a versão só texto, que fica no histórico depois da fala.
    /// </summary>
    private static async Task<(UserChatMessage Message, string TextOnly)> BuildUserMessageAsync(
        string message, IReadOnlyList<Attachment> attachments, CancellationToken ct)
    {
        if (attachments.Count == 0) return (new UserChatMessage(message), message);

        var text = new System.Text.StringBuilder(message);
        var parts = new List<ChatMessageContentPart>();
        var notes = new List<string>();

        foreach (var file in attachments)
        {
            if (!File.Exists(file.Path))
            {
                notes.Add($"{file.Name} (arquivo não encontrado)");
                continue;
            }

            if (file.IsImage)
            {
                parts.Add(ChatMessageContentPart.CreateImagePart(BinaryData.FromBytes(await File.ReadAllBytesAsync(file.Path, ct)), file.ContentType));
                notes.Add($"{file.Name} (imagem)");
            }
            else if (file.IsPdf)
            {
                parts.Add(ChatMessageContentPart.CreateFilePart(BinaryData.FromBytes(await File.ReadAllBytesAsync(file.Path, ct)), file.ContentType, file.Name));
                notes.Add($"{file.Name} (PDF)");
            }
            else if (file.IsText)
            {
                var content = await File.ReadAllTextAsync(file.Path, ct);
                if (content.Length > MaxInlineTextChars) content = content[..MaxInlineTextChars] + "\n(…truncado)";
                text.Append($"\n\n--- {file.Name} ---\n{content}\n--- fim de {file.Name} ---");
                notes.Add($"{file.Name} (texto)");
            }
            else
            {
                notes.Add($"{file.Name} (formato que este modelo não lê; peça ao Claude para abrir)");
            }
        }

        var noteLine = $"\n\n(anexos: {string.Join(", ", notes)})";
        parts.Insert(0, ChatMessageContentPart.CreateTextPart(text + noteLine));
        var textOnly = message + noteLine + "\n(o conteúdo dos anexos foi mostrado só na fala em que chegaram)";
        return (new UserChatMessage(parts), textOnly);
    }

    private static ChatCompletionOptions CreateOptions(AgentConfig config)
    {
        var options = new ChatCompletionOptions
        {
            Temperature = config.Temperature,
            MaxOutputTokenCount = config.MaxOutputTokens
        };
        if (!string.IsNullOrWhiteSpace(config.ReasoningEffort))
            options.ReasoningEffortLevel = new ChatReasoningEffortLevel(config.ReasoningEffort.ToLowerInvariant());
        return options;
    }

    public string? ExportState() => _log.Count == 0 ? null : JsonSerializer.Serialize(_log);

    /// <summary>Recarrega o histórico salvo. O system prompt é o atual (pode ter mudado no appsettings).</summary>
    public void ImportState(string state)
    {
        var entries = JsonSerializer.Deserialize<List<string[]>>(state) ?? [];
        foreach (var entry in entries)
        {
            _history.Add(entry[0] == "assistant" ? new AssistantChatMessage(entry[1]) : new UserChatMessage(entry[1]));
            _log.Add(entry);
        }
    }

    /// <summary>Soma o uso de todas as chamadas da fala (cada rodada de ferramenta é uma chamada à API).</summary>
    private sealed class UsageTotals
    {
        private long _input, _cached, _output;
        private bool _any;

        public void Add(ChatTokenUsage? usage)
        {
            if (usage is null) return;
            _any = true;
            _input += usage.InputTokenCount;
            _cached += usage.InputTokenDetails?.CachedTokenCount ?? 0;
            _output += usage.OutputTokenCount;
        }

        public (decimal? Cost, string? Summary) Calculate(PricingConfig? pricing, int toolCalls)
        {
            if (!_any) return (null, null);

            var summary = $"in {_input:N0} (cache {_cached:N0}) / out {_output:N0}"
                          + (toolCalls > 0 ? $" | {toolCalls} ferramenta(s)" : "");
            if (pricing is null) return (null, summary);

            var cost = ((_input - _cached) * pricing.InputPerMillion
                        + _cached * pricing.CachedInputPerMillion
                        + _output * pricing.OutputPerMillion) / 1_000_000m;
            return (cost, summary);
        }
    }
}

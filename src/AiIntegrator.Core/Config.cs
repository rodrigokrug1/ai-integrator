using System.Text.Json;

namespace AiIntegrator;

public sealed class OrchestratorConfig
{
    /// <summary>Identificador do projeto no portal (ex.: "meu-app").</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>
    /// Contexto do projeto (o que é, quem faz o quê, convenções, limites). Vai no system prompt
    /// de todas as IAs em todo chat. Se vazio, o portal usa o conteúdo de MissionFile.
    /// </summary>
    public string? ProjectContext { get; set; }

    /// <summary>Pasta do projeto onde o Claude Code vai trabalhar (ex.: o repositório do suas-gestao).</summary>
    public string Workspace { get; set; } = "";
    public string MissionFile { get; set; } = "missao.md";
    /// <summary>Como você aparece na conversa (ex.: "[Ana]:").</summary>
    public string HumanName { get; set; } = "Krug";
    /// <summary>Repositórios git dentro do workspace (relativos), para o git diff --stat. Vazio = o próprio workspace.</summary>
    public List<string> GitRepos { get; set; } = [];
    public int MaxRounds { get; set; } = 8;
    /// <summary>
    /// Quantas vezes, por mensagem sua, uma IA pode passar a vez a outra ("Nome:" ou "@Nome")
    /// antes de a conversa pausar esperando você. 0 = sem repasse automático.
    /// </summary>
    public int MaxHandoffs { get; set; } = 4;
    public string StopToken { get; set; } = "[CONCLUIDO]";
    /// <summary>Pausa ao fim de cada rodada para você continuar, intervir ou encerrar.</summary>
    public bool PauseEachRound { get; set; } = true;
    /// <summary>Anexa o "git diff --stat" do workspace após cada fala de um agente ClaudeCode.</summary>
    public bool AttachGitDiffStat { get; set; } = true;
    public string RunsDir { get; set; } = "runs";
    /// <summary>Comandos/arquivos lidos no workspace ao iniciar a sessão e entregues a todos os agentes.</summary>
    public List<StartupContextItem> StartupContext { get; set; } = [];
    /// <summary>Limite de caracteres por item do contexto inicial (controla tokens de entrada).</summary>
    public int StartupContextMaxChars { get; set; } = 6000;
    public List<AgentConfig> Agents { get; set; } = [];

    public static OrchestratorConfig Load(string path)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        return JsonSerializer.Deserialize<OrchestratorConfig>(File.ReadAllText(path), options)
               ?? throw new InvalidOperationException($"Config inválida: {path}");
    }
}

public sealed class AgentConfig
{
    public string Name { get; set; } = "";
    /// <summary>"ClaudeCode" ou "OpenAICompatible".</summary>
    public string Type { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Cor do agente no chat (hex, ex.: "#d97706").</summary>
    public string? Color { get; set; }

    // ---- OpenAICompatible (Muse, GPT, Gemini, Ollama, etc.) ----
    public string? Endpoint { get; set; }
    public string? Model { get; set; }
    /// <summary>Nome da variável de ambiente que guarda a chave (nunca a chave em si).</summary>
    public string? ApiKeyEnv { get; set; }
    /// <summary>Chave criptografada pelo portal (Data Protection). Tem prioridade sobre ApiKeyEnv.</summary>
    public string? ApiKeyProtected { get; set; }
    public float? Temperature { get; set; }
    /// <summary>Teto de tokens de saída por resposta (em modelos de raciocínio, inclui os tokens de raciocínio).</summary>
    public int? MaxOutputTokens { get; set; }
    /// <summary>"low", "medium" ou "high". Raciocínio também é cobrado como saída.</summary>
    public string? ReasoningEffort { get; set; }
    /// <summary>Preços por milhão de tokens, para calcular o custo de cada fala.</summary>
    public PricingConfig? Pricing { get; set; }

    /// <summary>Ferramentas do GitHub via tool calling (só para OpenAICompatible).</summary>
    public GitHubToolsConfig? GitHubTools { get; set; }

    // ---- Comum ----
    /// <summary>Regras de formato/tamanho da resposta, anexadas ao system prompt do agente.</summary>
    public string? ResponseRules { get; set; }

    // ---- ClaudeCode (claude -p, usando a assinatura) ----
    /// <summary>"claude" (instalador nativo) ou "claude.cmd" (instalação via npm no Windows).</summary>
    public string Executable { get; set; } = "claude";
    public string? ClaudeModel { get; set; }
    public string PermissionMode { get; set; } = "acceptEdits";
    public List<string> AllowedTools { get; set; } = [];
    public List<string> DisallowedTools { get; set; } = [];
    public int MaxTurnsPerCall { get; set; } = 30;
    public int TimeoutMinutes { get; set; } = 20;
}

public sealed class StartupContextItem
{
    public string Title { get; set; } = "";
    /// <summary>Executável (ex.: "gh", "git"). Use Command+Args ou File.</summary>
    public string? Command { get; set; }
    public string? Args { get; set; }
    /// <summary>Arquivo relativo ao workspace (ex.: "docs/sessoes/ESTADO.md").</summary>
    public string? File { get; set; }
}

public sealed class GitHubToolsConfig
{
    public bool Enabled { get; set; }
    /// <summary>Repositórios permitidos (owner/nome).</summary>
    public List<string> Repos { get; set; } = [];
    /// <summary>false = só leitura (issues, PRs, diff, checks).</summary>
    public bool AllowWrite { get; set; } = true;
    /// <summary>Labels que o agente pode usar ao criar issues.</summary>
    public List<string> AllowedLabels { get; set; } = [];
    /// <summary>Acrescentada a cada comentário/issue, já que o gh publica com o seu usuário.</summary>
    public string Signature { get; set; } = "— Muse (QA)";
    /// <summary>Limite de caracteres devolvidos por chamada (diffs grandes custam tokens de entrada).</summary>
    public int MaxChars { get; set; } = 15000;
    /// <summary>Consultas por fala antes de forçar a resposta. 0 = sem limite (cuidado com loops e custo).</summary>
    public int MaxCallsPerTurn { get; set; } = 20;
}

public sealed class PricingConfig
{
    public decimal InputPerMillion { get; set; }
    public decimal CachedInputPerMillion { get; set; }
    public decimal OutputPerMillion { get; set; }
}

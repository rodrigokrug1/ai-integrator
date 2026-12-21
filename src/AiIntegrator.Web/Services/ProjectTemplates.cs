namespace AiIntegrator.Web.Services;

/// <summary>Ponto de partida de projetos e agentes novos: genérico, sem nada de um projeto específico.</summary>
public static class ProjectTemplates
{
    public static OrchestratorConfig NewProject() => new()
    {
        HumanName = Environment.UserName,
        MaxRounds = 8,
        MaxHandoffs = 4,
        PauseEachRound = true,
        ProjectContext = """
            # Nome do projeto

            O que é, para quem é e o estado atual (uma ou duas frases).

            Repositório: `dono/repositorio`, stack principal.

            ## Quem faz o quê

            | Quem | Papel | Não faz |
            |---|---|---|
            | **Você** | Dono do produto: decide prioridade e escopo, revisa e faz o merge | — |
            | **Claude** | PO e dev: organiza as issues, implementa em branch própria, testa e abre o PR | Merge, push na `main`, deploy |
            | **Muse** | QA: revisa PRs no GitHub e publica o parecer | Merge |

            ## Quem verifica o quê

            - **Muse:** o GitHub (issues, PRs, diffs, CI).
            - **Claude:** o repositório local, o build e os testes.
            - **Só você:** produção, contas, custos e decisões de produto.

            ## Convenções

            - Uma branch por mudança, PR vinculado a uma issue.

            ## Limites

            - Nunca fazer merge, push na `main`, force push ou deploy.
            - Nunca ler nem gravar segredos.
            """,
        // O gh e o git rodam na pasta do projeto, então descobrem o repositório sozinhos.
        StartupContext =
        [
            new StartupContextItem { Title = "Issues abertas", Command = "gh", Args = "issue list --state open --limit 40" },
            new StartupContextItem { Title = "PRs abertos", Command = "gh", Args = "pr list --state open" },
            new StartupContextItem { Title = "Branch e status", Command = "git", Args = "status --short --branch" }
        ],
        Agents = [NewClaudeCode("Claude"), NewApiAgent("Muse")]
    };

    private static readonly string[] BranchPrefixes = ["feat", "fix", "refactor", "chore", "docs", "test", "perf", "ci"];

    public static AgentConfig NewClaudeCode(string name) => new()
    {
        Name = name,
        Type = "ClaudeCode",
        Role = "PO e desenvolvedor com acesso ao repositório. Organiza as issues, implementa em branch própria, testa, " +
               "commita, faz push da branch e abre o PR com as evidências. Roda em modo não interativo: comando fora da " +
               "lista de permitidos é negado sem prompt; nesse caso, peça o comando exato ao dono do projeto.",
        ResponseRules = "Relatórios de no máximo 150 palavras, sem colar código ou logs inteiros.",
        PermissionMode = "acceptEdits",
        AllowedTools =
        [
            "Read", "Edit", "Write", "Glob", "Grep",
            "Bash(git status *)", "Bash(git diff *)", "Bash(git log *)", "Bash(git show *)", "Bash(git add *)",
            "Bash(git commit *)", "Bash(git switch *)", "Bash(git checkout -b *)", "Bash(git fetch *)",
            "Bash(git pull --ff-only *)", "Bash(git branch *)", "Bash(git stash *)",
            .. BranchPrefixes.Select(p => $"Bash(git push -u origin {p}/*)"),
            .. BranchPrefixes.Select(p => $"Bash(git push origin {p}/*)"),
            "Bash(gh issue list *)", "Bash(gh issue view *)", "Bash(gh issue create *)", "Bash(gh issue comment *)",
            "Bash(gh issue edit *)", "Bash(gh issue close *)", "Bash(gh label list *)",
            "Bash(gh pr list *)", "Bash(gh pr view *)", "Bash(gh pr diff *)", "Bash(gh pr checks *)",
            "Bash(gh pr create *)", "Bash(gh pr edit *)", "Bash(gh pr comment *)"
        ],
        DisallowedTools =
        [
            "Bash(git push origin main *)", "Bash(git push -u origin main *)", "Bash(git push *:main)", "Bash(git push *:main *)",
            "Bash(git push --force *)", "Bash(git push -f *)", "Bash(git push * --force*)", "Bash(git push origin --delete *)",
            "Bash(git reset *)", "Bash(git clean *)", "Bash(git rebase *)",
            "Bash(gh pr merge *)", "Bash(gh pr review *)", "Bash(gh pr close *)", "Bash(gh api *)", "Bash(gh repo *)",
            "Bash(gh secret *)", "Bash(rm *)", "Bash(del *)", "Bash(ssh *)", "Bash(scp *)",
            "Read(**/*.pem)", "Read(**/.env)", "Read(**/appsettings.Production.json)"
        ]
    };

    /// <summary>IA via API compatível com OpenAI. Uma variável de chave por agente (MUSE_API_KEY, GPT_API_KEY...).</summary>
    public static AgentConfig NewApiAgent(string name) => new()
    {
        Name = name,
        Type = "OpenAICompatible",
        Role = "QA e revisor: confere o plano e as entregas contra os critérios de aceite e aponta riscos.",
        ResponseRules = "Máximo de 120 palavras, sem saudação nem repetição. Responda primeiro ao que te perguntaram.",
        Endpoint = "https://api.meta.ai/v1",
        Model = "muse-spark-1.1",
        ApiKeyEnv = $"{PortalStore.Slug(name).Replace('-', '_').ToUpperInvariant()}_API_KEY",
        ReasoningEffort = "low",
        MaxOutputTokens = 1500,
        Temperature = 0.3f
    };
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenAI.Chat;

namespace AiIntegrator.Tools;

/// <summary>
/// Ferramentas do GitHub oferecidas por tool calling a um modelo via API (ex.: Muse).
/// Cada chamada vira um comando "gh" com argumentos fixos: só os repositórios configurados,
/// só ler issues/PRs, comentar e criar issues. Nada de merge, review, labels ou "gh api".
/// O "gh" usa o login da máquina, então os comentários levam uma assinatura para identificar o autor.
/// </summary>
public sealed class GitHubToolset
{
    private readonly GitHubToolsConfig _config;
    private readonly string _workingDirectory;

    public IReadOnlyList<ChatTool> Tools { get; }
    public int MaxCallsPerTurn => _config.MaxCallsPerTurn;

    public GitHubToolset(GitHubToolsConfig config, string workingDirectory)
    {
        if (config.Repos.Count == 0)
            throw new InvalidOperationException("GitHubTools: informe ao menos um repositório em 'Repos'.");

        _config = config;
        _workingDirectory = workingDirectory;
        Tools = BuildTools();
    }

    private List<ChatTool> BuildTools()
    {
        var repo = new { type = "string", @enum = _config.Repos, description = "Repositório (owner/nome)." };
        var number = new { type = "integer", minimum = 1, description = "Número da issue ou do PR." };
        object RepoAndNumber() => new
        {
            type = "object",
            properties = new { repo, numero = number },
            required = new[] { "repo", "numero" },
            additionalProperties = false
        };

        var tools = new List<ChatTool>
        {
            Tool("ver_issue", "Lê uma issue com descrição, labels e comentários.", RepoAndNumber()),
            Tool("ver_pr", "Lê um PR com descrição, status e comentários.", RepoAndNumber()),
            Tool("ver_diff_pr", $"Lê o diff de um PR (limitado a {_config.MaxChars} caracteres).", RepoAndNumber()),
            Tool("ver_checks_pr", "Lê o resultado do CI (checks) de um PR.", RepoAndNumber())
        };

        if (!_config.AllowWrite) return tools;

        object Comment() => new
        {
            type = "object",
            properties = new { repo, numero = number, corpo = new { type = "string", description = "Texto em Markdown." } },
            required = new[] { "repo", "numero", "corpo" },
            additionalProperties = false
        };

        tools.Add(Tool("comentar_pr", "Publica um comentário em um PR (ex.: o Parecer QA).", Comment()));
        tools.Add(Tool("comentar_issue", "Publica um comentário em uma issue.", Comment()));
        tools.Add(Tool("criar_issue", "Cria uma issue de bug ou UX.", new
        {
            type = "object",
            properties = new
            {
                repo,
                titulo = new { type = "string" },
                corpo = new { type = "string", description = "Descrição e critérios de aceite, em Markdown." },
                labels = new { type = "array", items = new { type = "string", @enum = _config.AllowedLabels } }
            },
            required = new[] { "repo", "titulo", "corpo" },
            additionalProperties = false
        }));
        return tools;
    }

    private static ChatTool Tool(string name, string description, object schema) =>
        ChatTool.CreateFunctionTool(name, description, BinaryData.FromObjectAsJson(schema));

    /// <returns>O texto devolvido ao modelo e, para escritas, uma descrição curta da ação.</returns>
    public async Task<(string Result, string? Action)> ExecuteAsync(string name, BinaryData arguments, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(arguments.ToString());
            var args = doc.RootElement;

            var repo = args.GetProperty("repo").GetString() ?? "";
            if (!_config.Repos.Contains(repo))
                return ($"ERRO: repositório '{repo}' não permitido.", null);
            var shortRepo = repo.Split('/')[^1];

            switch (name)
            {
                case "ver_issue":
                    return (await GhAsync(["issue", "view", Number(args), "--repo", repo, "--comments"], null, ct), null);
                case "ver_pr":
                    return (await GhAsync(["pr", "view", Number(args), "--repo", repo, "--comments"], null, ct), null);
                case "ver_diff_pr":
                    return (await GhAsync(["pr", "diff", Number(args), "--repo", repo], null, ct), null);
                case "ver_checks_pr":
                    return (await GhAsync(["pr", "checks", Number(args), "--repo", repo], null, ct), null);
            }

            if (!_config.AllowWrite)
                return ($"ERRO: ferramenta '{name}' não disponível.", null);

            switch (name)
            {
                case "comentar_pr":
                {
                    var n = Number(args);
                    var result = await GhAsync(["pr", "comment", n, "--repo", repo, "--body-file", "-"], Signed(args), ct);
                    return (result, $"comentou no PR {shortRepo}#{n}");
                }
                case "comentar_issue":
                {
                    var n = Number(args);
                    var result = await GhAsync(["issue", "comment", n, "--repo", repo, "--body-file", "-"], Signed(args), ct);
                    return (result, $"comentou na issue {shortRepo}#{n}");
                }
                case "criar_issue":
                {
                    var title = args.GetProperty("titulo").GetString() ?? "";
                    var cmd = new List<string> { "issue", "create", "--repo", repo, "--title", title, "--body-file", "-" };
                    if (args.TryGetProperty("labels", out var labels))
                        foreach (var label in labels.EnumerateArray().Select(l => l.GetString()).OfType<string>())
                        {
                            if (!_config.AllowedLabels.Contains(label)) return ($"ERRO: label '{label}' não permitida.", null);
                            cmd.AddRange(["--label", label]);
                        }
                    var result = await GhAsync(cmd, Signed(args), ct);
                    return (result, $"criou a issue {result.Trim()}");
                }
                default:
                    return ($"ERRO: ferramenta desconhecida '{name}'.", null);
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return ($"ERRO: argumentos inválidos para '{name}': {ex.Message}", null);
        }
    }

    private static string Number(JsonElement args)
    {
        var n = args.GetProperty("numero").GetInt32();
        if (n < 1) throw new FormatException("numero deve ser maior que zero.");
        return n.ToString();
    }

    private string Signed(JsonElement args) =>
        $"{args.GetProperty("corpo").GetString()?.TrimEnd()}\n\n{_config.Signature}";

    private async Task<string> GhAsync(IEnumerable<string> arguments, string? stdin, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("gh")
        {
            WorkingDirectory = _workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = stdin is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (stdin is not null) psi.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Não foi possível iniciar o gh.");
        if (stdin is not null)
        {
            await p.StandardInput.WriteAsync(stdin);
            p.StandardInput.Close();
        }
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);

        // "gh pr checks" sai com código != 0 quando há check pendente ou falho, mas a saída é válida.
        var output = (await stdout).Trim();
        if (p.ExitCode != 0 && output.Length == 0)
            output = $"ERRO (exit {p.ExitCode}): {(await stderr).Trim()}";

        return output.Length > _config.MaxChars
            ? output[.._config.MaxChars] + $"\n(…truncado em {_config.MaxChars} caracteres)"
            : output;
    }
}

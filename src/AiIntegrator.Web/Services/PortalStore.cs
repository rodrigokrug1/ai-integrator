using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace AiIntegrator.Web.Services;

/// <summary>
/// Projetos e agentes do portal, salvos em data/portal.json na raiz do ai-integrator.
/// As chaves de API ficam criptografadas (Data Protection) e só valem nesta máquina e neste usuário;
/// o arquivo nunca guarda a chave em texto. Projetos podem ser exportados (sem chaves) e importados.
/// </summary>
public sealed class PortalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly IDataProtector _protector;
    private readonly ILogger<PortalStore> _logger;
    private PortalData _data;

    public string RootDir { get; }
    private string DataFile => Path.Combine(RootDir, "data", "portal.json");

    /// <remarks>
    /// A pasta de dados é, nesta ordem: a configuração "DataRoot" (appsettings.json ao lado do .exe ou
    /// variável de ambiente DataRoot); a pasta do repositório acima do portal (vale para "dotnet run" e para
    /// o executável publicado dentro do repositório, ex.: publish/); ou a própria pasta do portal.
    /// </remarks>
    public PortalStore(IDataProtectionProvider dataProtection, IWebHostEnvironment env, IConfiguration configuration, ILogger<PortalStore> logger)
    {
        // Propósito mantido com o nome antigo (IaIntegrator): mudá-lo invalidaria as chaves já salvas.
        _protector = dataProtection.CreateProtector("IaIntegrator.ApiKeys.v1");
        _logger = logger;
        RootDir = ResolveRoot(configuration, env.ContentRootPath);
        _data = File.Exists(DataFile) ? Read() : new PortalData();
    }

    public IReadOnlyList<OrchestratorConfig> Projects
    {
        get { lock (_sync) return [.. _data.Projects]; }
    }

    public string? ActiveProjectId
    {
        get => _data.ActiveProjectId ?? Projects.FirstOrDefault()?.Id;
        set
        {
            lock (_sync)
            {
                _data.ActiveProjectId = value;
                Write();
            }
        }
    }

    /// <summary>Cópia independente do projeto, para editar sem afetar a sessão em andamento.</summary>
    public OrchestratorConfig? Get(string id)
    {
        lock (_sync)
        {
            var project = _data.Projects.FirstOrDefault(p => p.Id == id);
            return project is null ? null : Clone(project);
        }
    }

    public void Save(OrchestratorConfig project)
    {
        if (string.IsNullOrWhiteSpace(project.Id)) throw new InvalidOperationException("Informe o identificador do projeto.");
        lock (_sync)
        {
            var index = _data.Projects.FindIndex(p => p.Id == project.Id);
            if (index >= 0) _data.Projects[index] = Clone(project);
            else _data.Projects.Add(Clone(project));
            Write();
        }
    }

    public void Delete(string id)
    {
        lock (_sync)
        {
            _data.Projects.RemoveAll(p => p.Id == id);
            if (_data.ActiveProjectId == id) _data.ActiveProjectId = null;
            Write();
        }
    }

    public void SetApiKey(AgentConfig agent, string? plainKey) =>
        agent.ApiKeyProtected = string.IsNullOrWhiteSpace(plainKey) ? null : _protector.Protect(plainKey.Trim());

    /// <summary>Chave salva no portal; se não houver, a variável de ambiente configurada.</summary>
    public string? ResolveApiKey(AgentConfig agent)
    {
        if (agent.ApiKeyProtected is { Length: > 0 } protectedKey)
        {
            try
            {
                return _protector.Unprotect(protectedKey);
            }
            catch (CryptographicException ex)
            {
                _logger.LogWarning(ex, "Não foi possível descriptografar a chave de {Agent}; cadastre-a de novo.", agent.Name);
                return null;
            }
        }
        return AgentFactory.FromEnvironment(agent);
    }

    public string RunsDir(OrchestratorConfig project) =>
        Path.IsPathRooted(project.RunsDir) ? project.RunsDir : Path.Combine(RootDir, project.RunsDir);

    /// <summary>Contexto do projeto: o editado no portal ou, se vazio, o arquivo indicado em MissionFile.</summary>
    public string Context(OrchestratorConfig project)
    {
        if (!string.IsNullOrWhiteSpace(project.ProjectContext)) return project.ProjectContext.Trim();
        if (string.IsNullOrWhiteSpace(project.MissionFile)) return "";
        var path = Path.IsPathRooted(project.MissionFile) ? project.MissionFile : Path.Combine(RootDir, project.MissionFile);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    private PortalData Read() =>
        JsonSerializer.Deserialize<PortalData>(File.ReadAllText(DataFile), JsonOptions) ?? new PortalData();

    private void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DataFile)!);
        var tmp = DataFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_data, JsonOptions));
        File.Move(tmp, DataFile, overwrite: true);
    }

    /// <summary>JSON do projeto para compartilhar: sem chaves (elas só valem nesta máquina).</summary>
    public string? Export(string id)
    {
        var project = Get(id);
        if (project is null) return null;
        foreach (var agent in project.Agents) agent.ApiKeyProtected = null;
        project.ProjectContext = Context(project);
        return JsonSerializer.Serialize(project, JsonOptions);
    }

    /// <summary>
    /// Importa um projeto exportado (ou um appsettings do console). Chaves vindas de outra máquina são
    /// descartadas; se o identificador já existir, ganha um sufixo.
    /// </summary>
    public OrchestratorConfig Import(string json)
    {
        var project = JsonSerializer.Deserialize<OrchestratorConfig>(json, JsonOptions)
                      ?? throw new InvalidOperationException("Arquivo de projeto vazio.");
        if (project.Agents.Count == 0) throw new InvalidOperationException("O arquivo não tem agentes: não parece um projeto exportado.");

        foreach (var agent in project.Agents) agent.ApiKeyProtected = null;
        project.Name = string.IsNullOrWhiteSpace(project.Name) ? "Projeto importado" : project.Name;
        var baseId = Slug(string.IsNullOrWhiteSpace(project.Id) ? project.Name : project.Id);
        project.Id = baseId;
        for (var n = 2; Get(project.Id) is not null; n++) project.Id = $"{baseId}-{n}";
        project.RunsDir = $"runs/{project.Id}";
        project.ProjectContext = Context(project);
        project.MissionFile = "";

        Save(project);
        return project;
    }

    public static string Slug(string text) =>
        new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');

    private static OrchestratorConfig Clone(OrchestratorConfig project) =>
        JsonSerializer.Deserialize<OrchestratorConfig>(JsonSerializer.Serialize(project, JsonOptions), JsonOptions)!;

    /// <summary>Pasta de dados (data\, runs\, logs\). Ordem de busca descrita no construtor.</summary>
    public static string ResolveRoot(IConfiguration configuration, string contentRoot) =>
        configuration["DataRoot"] is { Length: > 0 } configured
            ? Path.GetFullPath(configured)
            : FindRoot(contentRoot);

    /// <summary>Sobe a partir do projeto web até a pasta que contém src\AiIntegrator.Web.</summary>
    private static string FindRoot(string contentRoot)
    {
        for (var dir = new DirectoryInfo(contentRoot); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AiIntegrator.Web")))
                return dir.FullName;
        return contentRoot;
    }

    private sealed class PortalData
    {
        public string? ActiveProjectId { get; set; }
        public List<OrchestratorConfig> Projects { get; set; } = [];
    }
}

using System.Text;
using AiIntegrator;
using AiIntegrator.Agents;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

// Uso (o portal web em src/AiIntegrator.Web faz o mesmo com interface):
//   dotnet run --project src/AiIntegrator                         nova sessão com a missão padrão
//   dotnet run --project src/AiIntegrator -- missoes/x.md         nova sessão com outra missão
//   dotnet run --project src/AiIntegrator -- --list               lista as sessões salvas
//   dotnet run --project src/AiIntegrator -- --resume last        retoma a mais recente
//   --config src/AiIntegrator/appsettings.suas-gestao.json        usa outro projeto
var appRoot = FindAppRoot();

var configArg = GetOption(args, "--config");
var resumeArg = GetOption(args, "--resume");

var configPath = configArg is not null
    ? ResolveUserPath(configArg, appRoot)
    : FirstExisting(Path.Combine(appRoot, "src", "AiIntegrator", "appsettings.json"),
                    Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
var config = OrchestratorConfig.Load(configPath);
var runsDir = Path.IsPathRooted(config.RunsDir) ? config.RunsDir : Path.Combine(appRoot, config.RunsDir);

if (args.Contains("--list"))
{
    ListSessions(runsDir);
    return 0;
}

if (!Directory.Exists(config.Workspace))
{
    Console.Error.WriteLine($"Workspace não encontrado: '{config.Workspace}'. Ajuste 'Workspace' em {configPath}.");
    return 1;
}

SessionState state;
string? mission = null;

if (resumeArg is not null)
{
    var path = SessionState.Find(runsDir, resumeArg);
    if (path is null)
    {
        Console.Error.WriteLine($"Sessão '{resumeArg}' não encontrada em {runsDir}. Veja as disponíveis com --list.");
        return 1;
    }
    state = SessionState.Load(path);
}
else
{
    var missionArg = args.FirstOrDefault(a => !a.StartsWith("--") && a != configArg);
    var missionPath = ResolveUserPath(missionArg ?? config.MissionFile, appRoot);
    if (!File.Exists(missionPath))
    {
        Console.Error.WriteLine($"Arquivo de missão não encontrado: '{missionPath}'.");
        return 1;
    }
    mission = File.ReadAllText(missionPath).Trim();
    state = SessionState.New(mission);
}

var engine = new ConversationEngine(config, AgentFactory.Create(config, AgentFactory.FromEnvironment), state, runsDir);
var colors = new Dictionary<string, ConsoleColor>();
ConsoleColor[] palette = [ConsoleColor.Cyan, ConsoleColor.Magenta, ConsoleColor.Green, ConsoleColor.Yellow, ConsoleColor.Blue];

engine.MessageAdded += message =>
{
    if (!colors.TryGetValue(message.Speaker, out var color))
        colors[message.Speaker] = color = palette[colors.Count % palette.Length];
    var meta = TranscriptFile.Meta(message);
    Console.ForegroundColor = color;
    Console.WriteLine(meta.Length > 0 ? $"\n━━ {message.Speaker} ━━ ({meta})" : $"\n━━ {message.Speaker} ━━");
    Console.ResetColor();
    Console.WriteLine(message.Text);
};
engine.AgentActivity += (agent, activity) =>
{
    if (activity is null) return;
    Console.ForegroundColor = ConsoleColor.DarkGray;
    Console.WriteLine($"  … {agent}: {activity}");
    Console.ResetColor();
};

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

Console.WriteLine($"Sessão {state.RunId} — projeto em {config.Workspace}");

try
{
    await engine.BeginAsync(mission, cts.Token);
    await RunAsync();
}
catch (OperationCanceledException)
{
    Console.WriteLine("\nInterrompido. O estado foi salvo.");
}

PrintResumeHints();
return 0;

async Task RunAsync()
{
    for (var played = 0; played < config.MaxRounds; played++)
    {
        Console.WriteLine($"\n================ Rodada {state.Round} ================");
        if (await engine.RunRoundAsync(cts.Token))
        {
            engine.Finish($"Consenso: todos sinalizaram {config.StopToken}.");
            return;
        }
        if (config.PauseEachRound && !AskHuman())
        {
            engine.Finish("Encerrado por você.");
            return;
        }
    }
    engine.Finish($"Limite de {config.MaxRounds} rodadas desta execução atingido.");
}

// Enter = segue; texto = sua mensagem entra na conversa; "sair" = encerra.
bool AskHuman()
{
    Console.ForegroundColor = ConsoleColor.DarkGray;
    Console.Write("\n[Enter] continuar | digite para intervir | 'sair' encerra > ");
    Console.ResetColor();

    var input = Console.ReadLine();
    if (input is null || input.Trim().Equals("sair", StringComparison.OrdinalIgnoreCase)) return false;
    if (!string.IsNullOrWhiteSpace(input)) engine.AddHumanMessage(input);
    return true;
}

void PrintResumeHints()
{
    Console.WriteLine($"\nTranscrição: {engine.TranscriptPath}");
    Console.WriteLine($"Para retomar esta sessão: dotnet run --project src/AiIntegrator -- --resume {state.RunId}");
    foreach (var claude in engine.Agents.OfType<ClaudeCodeAgent>().Where(a => a.SessionId is not null))
        Console.WriteLine($"Para abrir a sessão do {claude.Name} no terminal (em {config.Workspace}): claude --resume {claude.SessionId}");
}

static void ListSessions(string runsDir)
{
    var sessions = SessionState.List(runsDir).ToList();
    if (sessions.Count == 0)
    {
        Console.WriteLine($"Nenhuma sessão salva em {runsDir}.");
        return;
    }
    Console.WriteLine($"{"Sessão",-16} {"Atualizada",-17} {"Rod.",4} {"Status",-10} Missão");
    foreach (var s in sessions)
    {
        var status = s.Finished ? "encerrada" : "aberta";
        var preview = s.MissionPreview.Length > 60 ? s.MissionPreview[..60] + "…" : s.MissionPreview;
        Console.WriteLine($"{s.RunId,-16} {s.UpdatedAt:dd/MM/yyyy HH:mm} {s.Round,4} {status,-10} {preview}");
    }
}

static string? GetOption(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static string FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists) ?? paths[0];

// Sobe a partir do executável até achar a pasta que contém src\AiIntegrator.
static string FindAppRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        if (Directory.Exists(Path.Combine(dir.FullName, "src", "AiIntegrator")))
            return dir.FullName;
    return Directory.GetCurrentDirectory();
}

// Absoluto: usa como está. Relativo: tenta a pasta atual e, se não existir, a raiz do ai-integrator.
static string ResolveUserPath(string path, string appRoot)
{
    if (Path.IsPathRooted(path)) return path;
    var fromCwd = Path.GetFullPath(path);
    return File.Exists(fromCwd) ? fromCwd : Path.GetFullPath(Path.Combine(appRoot, path));
}

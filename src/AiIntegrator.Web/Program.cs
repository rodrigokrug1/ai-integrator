using System.Diagnostics;
using System.Net.Sockets;
using AiIntegrator.Web.Components;
using AiIntegrator.Web.Services;
using Microsoft.AspNetCore.DataProtection;

// Executável publicado (pasta com wwwroot ao lado do .exe): a raiz é a pasta do executável,
// para funcionar aberto por duplo clique ou atalho, de qualquer pasta. Em desenvolvimento, nada muda.
var published = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = published ? AppContext.BaseDirectory : null
});

var url = (builder.Configuration["Urls"] ?? "http://localhost:5199").Split(';')[0];
var openBrowser = builder.Configuration.GetValue("OpenBrowser", !builder.Environment.IsDevelopment());

// Já está rodando? Só abre o navegador, em vez de falhar com a porta ocupada.
if (IsListening(url))
{
    if (openBrowser) OpenInBrowser(url);
    return;
}

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// Criptografa as chaves de API salvas no portal. No Windows, o anel de chaves fica no seu perfil, protegido por DPAPI.
// O nome "IaIntegrator" é anterior à troca para AiIntegrator e não deve mudar: as chaves já salvas dependem dele.
builder.Services.AddDataProtection().SetApplicationName("IaIntegrator");

builder.Services.AddSingleton<PortalStore>();
builder.Services.AddSingleton<ChatManager>();
builder.Services.AddSingleton<AgentTester>();
builder.Services.AddSingleton<MarkdownRenderer>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// Exporta o projeto em JSON, sem chaves de API, para compartilhar ou fazer backup.
app.MapGet("/projetos/{id}/exportar", (string id, PortalStore store) =>
    store.Export(id) is { } json
        ? Results.File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", $"{id}.json")
        : Results.NotFound());

// Anexos dos chats (miniaturas e downloads). Só arquivos da pasta do chat; o portal escuta só em localhost.
app.MapGet("/anexos/{chatId}/{fileName}", (string chatId, string fileName, ChatManager chats) =>
    chats.AttachmentPath(chatId, fileName) is { } path
        ? Results.File(path, AttachmentTypes.Resolve(path) ?? "application/octet-stream", enableRangeProcessing: true)
        : Results.NotFound());

if (openBrowser) app.Lifetime.ApplicationStarted.Register(() => OpenInBrowser(url));

app.Run();

static bool IsListening(string address)
{
    var uri = new Uri(address);
    try
    {
        using var client = new TcpClient();
        return client.ConnectAsync(uri.Host, uri.Port).Wait(TimeSpan.FromMilliseconds(500)) && client.Connected;
    }
    catch (Exception ex) when (ex is SocketException or AggregateException)
    {
        return false;
    }
}

static void OpenInBrowser(string address)
{
    try
    {
        Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
    {
        Console.WriteLine($"Abra {address} no navegador.");
    }
}

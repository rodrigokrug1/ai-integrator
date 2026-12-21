using AiIntegrator.Web.Components;
using AiIntegrator.Web.Services;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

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

app.Run();

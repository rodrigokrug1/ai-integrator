using System.Runtime.CompilerServices;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;

namespace AiIntegrator.Web.Services;

/// <summary>
/// Renderiza o Markdown das falas. HTML cru é desativado e links só aceitam http(s), mailto e âncoras,
/// porque o texto vem de modelos e de conteúdo do GitHub.
/// </summary>
public sealed class MarkdownRenderer
{
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    // Cada mensagem é renderizada uma vez; o cache some junto com a mensagem.
    private readonly ConditionalWeakTable<TurnMessage, string> _cache = new();

    public MarkupString Render(TurnMessage message) =>
        new(_cache.GetValue(message, m => ToHtml(m.Text)));

    public MarkupString Render(string markdown) => new(ToHtml(markdown));

    private string ToHtml(string markdown)
    {
        var document = Markdown.Parse(markdown ?? "", _pipeline);
        foreach (var link in document.Descendants<LinkInline>())
            if (!IsSafe(link.Url)) link.Url = "#";

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        _pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();
        return writer.ToString();
    }

    private static bool IsSafe(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#') || url.StartsWith('/')) return true;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return uri.Scheme is "http" or "https" or "mailto";
        return !url.Contains(':');
    }
}

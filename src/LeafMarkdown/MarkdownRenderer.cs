using System.Globalization;
using System.Net;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace LeafMarkdown;

// PlainText: the document couldn't be rendered as Markdown and Html shows its source instead.
// TooLarge: the result is too big for the page and Html is only a note about it.
internal readonly record struct RenderedText(string Html, bool PlainText, bool TooLarge = false);

internal static class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseYamlFrontMatter()
        .UseEmphasisExtras()
        .UsePipeTables()
        .UseGridTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UseFootnotes()
        .UseListExtras()
        .UseAlertBlocks()
        // GitHub's :shortcode: emoji. Text smileys like :) stay as typed.
        .UseEmojiAndSmiley(enableSmileys: false)
        .Build();

    // Characters of HTML the preview takes. Messages to the page can't hold a text over 166 million.
    public const int MaxHtml = 150_000_000;

    private static readonly RenderedText Note = new(
        "<p data-line=\"0\"><strong>This document is too large to preview.</strong> You can read and edit its text in Edit mode.</p>", false, true);

    // Never throws: Markdig gives up on some documents (e.g. quotes nested over 128 levels), and those
    // are shown as they're written.
    public static RenderedText Render(string markdown, int maxHtml = MaxHtml)
    {
        try
        {
            string html;
            bool plain = false;
            try { html = ToHtml(markdown); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The HTML parser drops a line break right after <pre>, hence the extra one.
                html = "<pre data-line=\"0\">\n" + WebUtility.HtmlEncode(markdown) + "</pre>";
                plain = true;
            }
            return html.Length > maxHtml ? Note : new RenderedText(html, plain);
        }
        catch (OutOfMemoryException) { return Note; }
    }

    // Every block carries data-line (its 0-based source line), which the page uses to keep the
    // editor and the preview scrolled together and to map outline entries and task boxes to lines.
    public static string ToHtml(string markdown)
    {
        var document = Markdown.Parse(markdown, Pipeline);
        foreach (var block in document.Descendants<Block>())
            block.GetAttributes().AddProperty("data-line", block.Line.ToString(CultureInfo.InvariantCulture));

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();
        return writer.ToString();
    }
}

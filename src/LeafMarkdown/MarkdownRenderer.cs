using System.Globalization;
using System.Net;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace LeafMarkdown;

// PlainText: the document couldn't be rendered as Markdown and Html shows its source instead.
internal readonly record struct RenderedText(string Html, bool PlainText);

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

    // Never throws: Markdig gives up on some documents (e.g. quotes nested over 128 levels), and those
    // are shown as they're written.
    public static RenderedText Render(string markdown)
    {
        try { return new RenderedText(ToHtml(markdown), false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The HTML parser drops a line break right after <pre>, hence the extra one.
            return new RenderedText("<pre data-line=\"0\">\n" + WebUtility.HtmlEncode(markdown) + "</pre>", true);
        }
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

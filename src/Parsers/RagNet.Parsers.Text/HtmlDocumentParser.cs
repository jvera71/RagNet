using HtmlAgilityPack;
using RagNet.Abstractions;

namespace RagNet.Parsers.Text;

/// <summary>
/// Parser for HTML documents (.html, .htm) using HtmlAgilityPack.
/// Maps heading tags (h1-h6) to a section hierarchy and paragraphs/lists/tables/quotes/code
/// to the corresponding <see cref="DocumentNodeType"/>. Script and style content is ignored.
/// </summary>
public class HtmlDocumentParser : IDocumentParser
{
    /// <summary>
    /// Supported file extensions for this parser.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".html", ".htm" };

    /// <summary>
    /// Parses an HTML document from a stream and returns its hierarchical representation.
    /// </summary>
    /// <param name="documentStream">Stream of the source file.</param>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Root node of the document's hierarchical tree.</returns>
    public async Task<DocumentNode> ParseAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var htmlDoc = new HtmlDocument();
            htmlDoc.Load(documentStream);

            var rootNode = new DocumentNode
            {
                NodeType = DocumentNodeType.Document,
                Content = fileName,
                Level = 0,
                Metadata = new Dictionary<string, object> { { "fileName", fileName } },
                Children = new List<DocumentNode>()
            };

            var sectionStack = new Stack<DocumentNode>();
            sectionStack.Push(rootNode);

            var body = htmlDoc.DocumentNode.SelectSingleNode("//body") ?? htmlDoc.DocumentNode;
            Walk(body, sectionStack, ct);

            return rootNode;
        }, ct);
    }

    private void Walk(HtmlNode node, Stack<DocumentNode> sectionStack, CancellationToken ct)
    {
        foreach (var child in node.ChildNodes)
        {
            ct.ThrowIfCancellationRequested();

            if (child.NodeType != HtmlNodeType.Element)
            {
                continue;
            }

            var name = child.Name.ToLowerInvariant();

            if (name is "script" or "style" or "head" or "noscript")
            {
                continue;
            }

            if (name.Length == 2 && name[0] == 'h' && char.IsDigit(name[1]))
            {
                int level = name[1] - '0';
                AddHeading(sectionStack, GetText(child), level);
                continue;
            }

            switch (name)
            {
                case "p":
                    AddContent(sectionStack, DocumentNodeType.Paragraph, GetText(child));
                    break;
                case "li":
                    AddContent(sectionStack, DocumentNodeType.ListItem, GetText(child));
                    break;
                case "blockquote":
                    AddContent(sectionStack, DocumentNodeType.Quote, GetText(child));
                    break;
                case "pre":
                case "code":
                    AddContent(sectionStack, DocumentNodeType.CodeBlock, GetText(child));
                    break;
                case "table":
                    AddContent(sectionStack, DocumentNodeType.Table, ExtractTable(child));
                    break;
                default:
                    // Recurse into structural containers (div, section, article, ul, ol, body, ...).
                    Walk(child, sectionStack, ct);
                    break;
            }
        }
    }

    private static void AddHeading(Stack<DocumentNode> sectionStack, string content, int level)
    {
        if (string.IsNullOrWhiteSpace(content)) return;

        while (sectionStack.Count > 1 && sectionStack.Peek().Level >= level)
        {
            sectionStack.Pop();
        }

        var headingNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Heading,
            Content = content,
            Level = level,
            Children = new List<DocumentNode>()
        };

        var sectionNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Section,
            Content = content,
            Level = level,
            Children = new List<DocumentNode> { headingNode }
        };

        ((List<DocumentNode>)sectionStack.Peek().Children).Add(sectionNode);
        sectionStack.Push(sectionNode);
    }

    private static void AddContent(Stack<DocumentNode> sectionStack, DocumentNodeType type, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;

        var node = new DocumentNode
        {
            NodeType = type,
            Content = content,
            Level = sectionStack.Peek().Level + 1,
            Children = new List<DocumentNode>()
        };
        ((List<DocumentNode>)sectionStack.Peek().Children).Add(node);
    }

    private static string GetText(HtmlNode node)
    {
        return HtmlEntity.DeEntitize(node.InnerText ?? string.Empty)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();
    }

    private static string ExtractTable(HtmlNode table)
    {
        var rows = new List<string>();
        foreach (var tr in table.Descendants("tr"))
        {
            var cells = tr.Descendants()
                .Where(n => n.Name is "td" or "th")
                .Select(GetText)
                .ToList();
            if (cells.Count > 0)
            {
                rows.Add(string.Join(" | ", cells));
            }
        }
        return string.Join("\n", rows);
    }
}

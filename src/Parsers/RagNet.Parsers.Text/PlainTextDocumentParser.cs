using System.Text;
using RagNet.Abstractions;

namespace RagNet.Parsers.Text;

/// <summary>
/// Parser for plain text documents (.txt, .log).
/// Splits the text into blocks separated by blank lines. Short single-line blocks without
/// terminal punctuation are treated as section headings; everything else is a paragraph.
/// </summary>
public class PlainTextDocumentParser : IDocumentParser
{
    /// <summary>
    /// Supported file extensions for this parser.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".txt", ".log", ".text" };

    /// <summary>
    /// Parses a plain text document from a stream and returns its hierarchical representation.
    /// </summary>
    /// <param name="documentStream">Stream of the source file.</param>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Root node of the document's hierarchical tree.</returns>
    public async Task<DocumentNode> ParseAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        using var reader = new StreamReader(documentStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(ct);

        var rootNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Document,
            Content = fileName,
            Level = 0,
            Metadata = new Dictionary<string, object> { { "fileName", fileName } },
            Children = new List<DocumentNode>()
        };

        // Normalize line endings and split into blocks separated by one or more blank lines.
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var blocks = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);

        var currentSectionStack = new Stack<DocumentNode>();
        currentSectionStack.Push(rootNode);

        foreach (var rawBlock in blocks)
        {
            ct.ThrowIfCancellationRequested();
            var block = rawBlock.Trim();
            if (string.IsNullOrWhiteSpace(block)) continue;

            bool isSingleLine = !block.Contains('\n');
            bool looksLikeHeading = isSingleLine && block.Length < 60
                && !block.EndsWith('.') && !block.EndsWith(',') && !block.EndsWith(';');

            if (looksLikeHeading)
            {
                while (currentSectionStack.Count > 1) currentSectionStack.Pop();

                var sectionNode = new DocumentNode
                {
                    NodeType = DocumentNodeType.Section,
                    Content = block,
                    Level = 1,
                    Children = new List<DocumentNode>()
                };
                ((List<DocumentNode>)rootNode.Children).Add(sectionNode);
                currentSectionStack.Push(sectionNode);
            }
            else
            {
                var paragraphNode = new DocumentNode
                {
                    NodeType = DocumentNodeType.Paragraph,
                    Content = block.Replace('\n', ' '),
                    Level = currentSectionStack.Peek().Level + 1,
                    Children = new List<DocumentNode>()
                };
                ((List<DocumentNode>)currentSectionStack.Peek().Children).Add(paragraphNode);
            }
        }

        return rootNode;
    }
}

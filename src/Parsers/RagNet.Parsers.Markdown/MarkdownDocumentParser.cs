using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Markdig.Extensions.Tables;
using RagNet.Abstractions;

namespace RagNet.Parsers.Markdown;

/// <summary>
/// Parser for Markdown documents using Markdig.
/// Transforms Markdown content into a hierarchical DocumentNode tree.
/// </summary>
public class MarkdownDocumentParser : IDocumentParser
{
    /// <summary>
    /// Supported file extensions for this parser.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".md", ".markdown" };

    /// <summary>
    /// Parses a Markdown document from a stream and returns its hierarchical representation.
    /// </summary>
    /// <param name="documentStream">Stream of the source file.</param>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Root node of the document's hierarchical tree.</returns>
    public async Task<DocumentNode> ParseAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        using var reader = new StreamReader(documentStream, Encoding.UTF8);
        var markdownText = await reader.ReadToEndAsync(ct);

        var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
        var markdownDocument = Markdig.Markdown.Parse(markdownText, pipeline);

        var rootNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Document,
            Content = fileName,
            Level = 0,
            Metadata = new Dictionary<string, object> { { "fileName", fileName } },
            Children = new List<DocumentNode>()
        };

        var currentSectionStack = new Stack<DocumentNode>();
        currentSectionStack.Push(rootNode);

        foreach (var block in markdownDocument)
        {
            ProcessBlock(block, currentSectionStack);
        }

        return rootNode;
    }

    private void ProcessBlock(Block block, Stack<DocumentNode> sectionStack)
    {
        if (block is HeadingBlock headingBlock)
        {
            var level = headingBlock.Level;
            var content = ExtractLeafText(headingBlock);
            if (string.IsNullOrWhiteSpace(content)) return;
            
            // Pop sections from stack until we find a parent with a lower level.
            // Special rule: Level 1 and Level 2 headings are both treated as top-level siblings under the root.
            while (sectionStack.Count > 1)
            {
                var parentLevel = sectionStack.Peek().Level;
                if ((level <= 2 && parentLevel > 0) || (parentLevel >= level))
                {
                    sectionStack.Pop();
                }
                else
                {
                    break;
                }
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
        else
        {
            var node = ParseBlock(block, sectionStack.Peek().Level + 1);
            if (node != null)
            {
                ((List<DocumentNode>)sectionStack.Peek().Children).Add(node);
            }
        }
    }

    private DocumentNode? ParseBlock(Block block, int level)
    {
        if (block is LeafBlock leafBlock)
        {
            var content = ExtractLeafText(leafBlock);
            if (string.IsNullOrWhiteSpace(content)) return null;

            var nodeType = block switch
            {
                ParagraphBlock => DocumentNodeType.Paragraph,
                FencedCodeBlock or CodeBlock => DocumentNodeType.CodeBlock,
                _ => DocumentNodeType.Paragraph
            };

            return new DocumentNode
            {
                NodeType = nodeType,
                Content = content,
                Level = level,
                Children = new List<DocumentNode>()
            };
        }
        else if (block is QuoteBlock quoteBlock)
        {
            var children = new List<DocumentNode>();
            var contentBuilder = new StringBuilder();
            foreach (var childBlock in quoteBlock)
            {
                var childNode = ParseBlock(childBlock, level + 1);
                if (childNode != null)
                {
                    children.Add(childNode);
                    contentBuilder.AppendLine(childNode.Content);
                }
            }

            var content = contentBuilder.ToString().Trim();
            if (string.IsNullOrWhiteSpace(content) && children.Count == 0) return null;

            return new DocumentNode
            {
                NodeType = DocumentNodeType.Quote,
                Content = content,
                Level = level,
                Children = children
            };
        }
        else if (block is ListBlock listBlock)
        {
            var children = new List<DocumentNode>();
            foreach (var childBlock in listBlock)
            {
                var childNode = ParseBlock(childBlock, level + 1);
                if (childNode != null)
                {
                    children.Add(childNode);
                }
            }

            if (children.Count == 0) return null;

            return new DocumentNode
            {
                NodeType = DocumentNodeType.List,
                Content = string.Empty,
                Level = level,
                Children = children
            };
        }
        else if (block is ListItemBlock listItemBlock)
        {
            var children = new List<DocumentNode>();
            var contentBuilder = new StringBuilder();
            foreach (var childBlock in listItemBlock)
            {
                var childNode = ParseBlock(childBlock, level + 1);
                if (childNode != null)
                {
                    children.Add(childNode);
                    contentBuilder.AppendLine(childNode.Content);
                }
            }

            var content = contentBuilder.ToString().Trim();
            if (string.IsNullOrWhiteSpace(content) && children.Count == 0) return null;

            return new DocumentNode
            {
                NodeType = DocumentNodeType.ListItem,
                Content = content,
                Level = level,
                Children = children
            };
        }
        else if (block is Table table)
        {
            var sb = new StringBuilder();
            var children = new List<DocumentNode>();

            foreach (var rowObj in table)
            {
                if (rowObj is not TableRow row) continue;

                var rowContent = new List<string>();
                foreach (var cellObj in row)
                {
                    if (cellObj is not TableCell cell) continue;

                    var cellContentBuilder = new StringBuilder();
                    foreach (var cellBlock in cell)
                    {
                        var cellNode = ParseBlock(cellBlock, level + 3);
                        if (cellNode != null)
                        {
                            cellContentBuilder.Append(cellNode.Content).Append(" ");
                        }
                    }
                    rowContent.Add(cellContentBuilder.ToString().Trim());
                }

                var rowText = string.Join(" | ", rowContent);
                if (!string.IsNullOrWhiteSpace(rowText))
                {
                    sb.AppendLine(rowText);
                    children.Add(new DocumentNode
                    {
                        NodeType = DocumentNodeType.TableRow,
                        Content = rowText,
                        Level = level + 2,
                        Children = new List<DocumentNode>()
                    });
                }
            }

            var tableText = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(tableText)) return null;

            return new DocumentNode
            {
                NodeType = DocumentNodeType.Table,
                Content = tableText,
                Level = level,
                Children = children
            };
        }

        return null;
    }

    private string ExtractLeafText(LeafBlock leafBlock)
    {
        if (leafBlock.Inline != null)
        {
            var sb = new StringBuilder();
            AppendInlines(leafBlock.Inline, sb);
            return sb.ToString().Trim();
        }

        if (leafBlock.Lines.Lines != null)
        {
            return leafBlock.Lines.ToString().Trim();
        }

        return string.Empty;
    }

    private void AppendInlines(ContainerInline container, StringBuilder sb)
    {
        foreach (var inline in container)
        {
            if (inline is LiteralInline literal)
            {
                sb.Append(literal.Content.ToString());
            }
            else if (inline is ContainerInline childContainer)
            {
                AppendInlines(childContainer, sb);
            }
            else if (inline is LineBreakInline)
            {
                sb.AppendLine();
            }
            else
            {
                sb.Append(inline.ToString());
            }
        }
    }
}

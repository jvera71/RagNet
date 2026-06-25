using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using RagNet.Abstractions;
using A = DocumentFormat.OpenXml.Drawing;

namespace RagNet.Parsers.Office;

/// <summary>
/// Parser for PowerPoint documents (.pptx) using OpenXml.
/// Each slide becomes a section; the first text block on a slide is treated as its title.
/// </summary>
public class PowerPointDocumentParser : IDocumentParser
{
    /// <summary>
    /// Supported file extensions for this parser.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".pptx" };

    /// <summary>
    /// Parses a PowerPoint document from a stream and returns its hierarchical representation.
    /// </summary>
    /// <param name="documentStream">Stream of the source file.</param>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Root node of the document's hierarchical tree.</returns>
    public async Task<DocumentNode> ParseAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var rootNode = new DocumentNode
            {
                NodeType = DocumentNodeType.Document,
                Content = fileName,
                Level = 0,
                Metadata = new Dictionary<string, object> { { "fileName", fileName } },
                Children = new List<DocumentNode>()
            };

            using var presentation = PresentationDocument.Open(documentStream, false);
            var presentationPart = presentation.PresentationPart;
            var slideIdList = presentationPart?.Presentation?.SlideIdList;

            if (presentationPart == null || slideIdList == null)
            {
                return rootNode;
            }

            int slideNumber = 0;
            foreach (var slideId in slideIdList.Elements<SlideId>())
            {
                ct.ThrowIfCancellationRequested();
                slideNumber++;

                var relationshipId = slideId.RelationshipId?.Value;
                if (string.IsNullOrEmpty(relationshipId))
                {
                    continue;
                }

                if (presentationPart.GetPartById(relationshipId) is not SlidePart slidePart || slidePart.Slide == null)
                {
                    continue;
                }

                ProcessSlide(slidePart, slideNumber, rootNode);
            }

            return rootNode;
        }, ct);
    }

    private static void ProcessSlide(SlidePart slidePart, int slideNumber, DocumentNode rootNode)
    {
        if (slidePart.Slide is null)
        {
            return;
        }

        string? title = null;
        var titleShape = slidePart.Slide.Descendants<Shape>()
            .FirstOrDefault(s => 
            {
                var type = s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value;
                return type == PlaceholderValues.Title || type == PlaceholderValues.CenteredTitle;
            });

        if (titleShape != null)
        {
            var paragraphs = titleShape.Descendants<A.Paragraph>();
            var titleText = string.Join(" ", paragraphs.Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text)).Trim())).Trim();
            if (!string.IsNullOrWhiteSpace(titleText))
            {
                title = titleText;
            }
        }

        // Get paragraphs not belonging to the title shape
        var bodyBlocks = new List<string>();
        foreach (var paragraph in slidePart.Slide.Descendants<A.Paragraph>())
        {
            if (titleShape != null && titleShape.Descendants<A.Paragraph>().Contains(paragraph))
            {
                continue;
            }

            var text = string.Concat(paragraph.Descendants<A.Text>().Select(t => t.Text));
            if (!string.IsNullOrWhiteSpace(text))
            {
                bodyBlocks.Add(text.Trim());
            }
        }

        if (title == null)
        {
            if (bodyBlocks.Count == 0)
            {
                if (slidePart.NotesSlidePart == null)
                {
                    return;
                }
                title = "Untitled Slide";
            }
            else
            {
                title = bodyBlocks[0];
                bodyBlocks.RemoveAt(0);
            }
        }

        var sectionNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Section,
            Content = $"Slide {slideNumber}: {title}",
            Level = 1,
            Metadata = new Dictionary<string, object> { { "slide", slideNumber } },
            Children = new List<DocumentNode>()
        };

        var headingNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Heading,
            Content = title,
            Level = 1,
            Metadata = new Dictionary<string, object> { { "slide", slideNumber } },
            Children = new List<DocumentNode>()
        };
        ((List<DocumentNode>)sectionNode.Children).Add(headingNode);

        if (bodyBlocks.Count > 0)
        {
            var body = new StringBuilder();
            foreach (var block in bodyBlocks)
            {
                body.AppendLine(block);
            }

            var paragraphNode = new DocumentNode
            {
                NodeType = DocumentNodeType.Paragraph,
                Content = body.ToString().Trim(),
                Level = 2,
                Metadata = new Dictionary<string, object> { { "slide", slideNumber } },
                Children = new List<DocumentNode>()
            };
            ((List<DocumentNode>)sectionNode.Children).Add(paragraphNode);
        }

        // Process Speaker Notes
        var notesSlidePart = slidePart.NotesSlidePart;
        if (notesSlidePart?.NotesSlide != null)
        {
            var notesBlocks = new List<string>();
            foreach (var paragraph in notesSlidePart.NotesSlide.Descendants<A.Paragraph>())
            {
                var text = string.Concat(paragraph.Descendants<A.Text>().Select(t => t.Text));
                if (!string.IsNullOrWhiteSpace(text))
                {
                    notesBlocks.Add(text.Trim());
                }
            }

            if (notesBlocks.Count > 0)
            {
                var notesContent = string.Join("\n", notesBlocks);
                var notesNode = new DocumentNode
                {
                    NodeType = DocumentNodeType.Paragraph,
                    Content = notesContent,
                    Level = 2,
                    Metadata = new Dictionary<string, object>
                    {
                        { "slide", slideNumber },
                        { "isNotes", true }
                    },
                    Children = new List<DocumentNode>()
                };
                ((List<DocumentNode>)sectionNode.Children).Add(notesNode);
            }
        }

        ((List<DocumentNode>)rootNode.Children).Add(sectionNode);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Office;
using Xunit;

namespace RagNet.Parsers.Office.Tests;

public class PowerPointDocumentParserTests
{
    [Fact]
    public void SupportedExtensions_ContainsPptx()
    {
        new PowerPointDocumentParser().SupportedExtensions.Should().Contain(".pptx");
    }

    [Fact]
    public async Task ParseAsync_EmptyStream_Throws()
    {
        var parser = new PowerPointDocumentParser();
        using var stream = new MemoryStream(Array.Empty<byte>());
        await Assert.ThrowsAnyAsync<Exception>(async () => await parser.ParseAsync(stream, "deck.pptx"));
    }

    [Fact]
    public async Task ParseAsync_WithPlaceholderTitle_IdentifiesTitleCorrectly()
    {
        // Arrange
        var parser = new PowerPointDocumentParser();
        var pptxBytes = CreatePowerPointBytes(new[]
        {
            (Title: "Slide Title", BodyLines: new[] { "Body line 1", "Body line 2" }, NotesLines: (string[]?)null)
        });
        using var stream = new MemoryStream(pptxBytes);

        // Act
        var result = await parser.ParseAsync(stream, "test.pptx");

        // Assert
        result.Should().NotBeNull();
        var section = result.Children.First();
        section.NodeType.Should().Be(DocumentNodeType.Section);
        section.Content.Should().Be("Slide 1: Slide Title");

        var heading = section.Children.First(c => c.NodeType == DocumentNodeType.Heading);
        heading.Content.Should().Be("Slide Title");

        var paragraph = section.Children.First(c => c.NodeType == DocumentNodeType.Paragraph);
        paragraph.Content.Replace("\r\n", "\n").Should().Be("Body line 1\nBody line 2");
    }

    [Fact]
    public async Task ParseAsync_WithSpeakerNotes_ExtractsNotesCorrectly()
    {
        // Arrange
        var parser = new PowerPointDocumentParser();
        var pptxBytes = CreatePowerPointBytes(new[]
        {
            (Title: "Title", BodyLines: new[] { "Body" }, NotesLines: new[] { "Note line 1", "Note line 2" })
        });
        using var stream = new MemoryStream(pptxBytes);

        // Act
        var result = await parser.ParseAsync(stream, "test.pptx");

        // Assert
        result.Should().NotBeNull();
        var section = result.Children.First();
        
        var notesNode = section.Children.FirstOrDefault(c => c.NodeType == DocumentNodeType.Paragraph && c.Metadata.ContainsKey("isNotes"));
        notesNode.Should().NotBeNull();
        notesNode!.Content.Replace("\r\n", "\n").Should().Be("Note line 1\nNote line 2");
        notesNode.Metadata["isNotes"].Should().Be(true);
    }

    [Fact]
    public async Task ParseAsync_WithoutPlaceholder_FallsBackToFirstTextBlock()
    {
        // Arrange
        var parser = new PowerPointDocumentParser();
        // Set Title as null so it doesn't add a title placeholder shape
        var pptxBytes = CreatePowerPointBytes(new[]
        {
            (Title: (string?)null, BodyLines: new[] { "Fallback Title", "Body line" }, NotesLines: (string[]?)null)
        });
        using var stream = new MemoryStream(pptxBytes);

        // Act
        var result = await parser.ParseAsync(stream, "test.pptx");

        // Assert
        result.Should().NotBeNull();
        var section = result.Children.First();
        section.Content.Should().Be("Slide 1: Fallback Title");

        var heading = section.Children.First(c => c.NodeType == DocumentNodeType.Heading);
        heading.Content.Should().Be("Fallback Title");

        var paragraph = section.Children.First(c => c.NodeType == DocumentNodeType.Paragraph);
        paragraph.Content.Should().Be("Body line");
    }

    private static byte[] CreatePowerPointBytes((string? Title, string[] BodyLines, string[]? NotesLines)[] slides)
    {
        using var stream = new MemoryStream();
        using (var presentationDoc = PresentationDocument.Create(stream, PresentationDocumentType.Presentation))
        {
            var presentationPart = presentationDoc.AddPresentationPart();
            presentationPart.Presentation = new Presentation();
            var slideIdList = new SlideIdList();
            presentationPart.Presentation.Append(slideIdList);

            uint slideIdVal = 256;
            foreach (var (title, bodyLines, notesLines) in slides)
            {
                var slidePart = presentationPart.AddNewPart<SlidePart>();
                var relId = presentationPart.GetIdOfPart(slidePart);

                var slideId = new SlideId { Id = slideIdVal++, RelationshipId = relId };
                slideIdList.Append(slideId);

                // Create slide content
                var slide = new Slide(new CommonSlideData(new ShapeTree()));
                slidePart.Slide = slide;

                var shapeTree = slide.CommonSlideData.ShapeTree;

                // Add Title Shape if specified
                if (title != null)
                {
                    var titleShape = new Shape(
                        new NonVisualShapeProperties(
                            new NonVisualDrawingProperties { Id = 1U, Name = "Title 1" },
                            new NonVisualShapeDrawingProperties(),
                            new ApplicationNonVisualDrawingProperties(
                                new PlaceholderShape { Type = PlaceholderValues.Title }
                            )
                        ),
                        new ShapeProperties(),
                        new TextBody(
                            new DocumentFormat.OpenXml.Drawing.BodyProperties(),
                            new DocumentFormat.OpenXml.Drawing.ListStyle(),
                            new DocumentFormat.OpenXml.Drawing.Paragraph(
                                new DocumentFormat.OpenXml.Drawing.Run(
                                    new DocumentFormat.OpenXml.Drawing.Text(title)
                                )
                            )
                        )
                    );
                    shapeTree.Append(titleShape);
                }

                // Add Body shapes
                foreach (var line in bodyLines)
                {
                    var bodyShape = new Shape(
                        new NonVisualShapeProperties(
                            new NonVisualDrawingProperties { Id = 2U, Name = "Content 1" },
                            new NonVisualShapeDrawingProperties(),
                            new ApplicationNonVisualDrawingProperties()
                        ),
                        new ShapeProperties(),
                        new TextBody(
                            new DocumentFormat.OpenXml.Drawing.BodyProperties(),
                            new DocumentFormat.OpenXml.Drawing.ListStyle(),
                            new DocumentFormat.OpenXml.Drawing.Paragraph(
                                new DocumentFormat.OpenXml.Drawing.Run(
                                    new DocumentFormat.OpenXml.Drawing.Text(line)
                                )
                            )
                        )
                    );
                    shapeTree.Append(bodyShape);
                }

                // Add Notes if specified
                if (notesLines != null && notesLines.Length > 0)
                {
                    var notesSlidePart = slidePart.AddNewPart<NotesSlidePart>();
                    var notesSlide = new NotesSlide(new CommonSlideData(new ShapeTree()));
                    notesSlidePart.NotesSlide = notesSlide;

                    var notesShapeTree = notesSlide.CommonSlideData.ShapeTree;
                    foreach (var noteLine in notesLines)
                    {
                        var noteShape = new Shape(
                            new NonVisualShapeProperties(
                                new NonVisualDrawingProperties { Id = 3U, Name = "Notes 1" },
                                new NonVisualShapeDrawingProperties(),
                                new ApplicationNonVisualDrawingProperties()
                            ),
                            new ShapeProperties(),
                            new TextBody(
                                new DocumentFormat.OpenXml.Drawing.BodyProperties(),
                                new DocumentFormat.OpenXml.Drawing.ListStyle(),
                                new DocumentFormat.OpenXml.Drawing.Paragraph(
                                    new DocumentFormat.OpenXml.Drawing.Run(
                                        new DocumentFormat.OpenXml.Drawing.Text(noteLine)
                                    )
                                )
                            )
                        );
                        notesShapeTree.Append(noteShape);
                    }
                }
            }
            presentationPart.Presentation.Save();
        }
        return stream.ToArray();
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Office;
using Xunit;

namespace RagNet.Parsers.Office.Tests;

public class WordDocumentParserTests
{
    [Fact]
    public async Task ParseAsync_EmptyStream_ThrowsExceptionOrReturnsEmpty()
    {
        var parser = new WordDocumentParser();
        using var stream = new MemoryStream(new byte[0]);
        await Assert.ThrowsAnyAsync<Exception>(async () => await parser.ParseAsync(stream, "test.docx"));
    }

    [Theory]
    [InlineData("Heading1", 1)]
    [InlineData("Títulode2", 2)]
    [InlineData("Título 3", 3)]
    [InlineData("Titulo4", 4)]
    public async Task ParseAsync_WithHeadingStyles_CorrectlyIdentifiesHeadings(string styleId, int expectedLevel)
    {
        // Arrange
        var parser = new WordDocumentParser();
        using var stream = new MemoryStream();
        
        using (var wordDocument = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = wordDocument.AddMainDocumentPart();
            mainPart.Document = new Document(
                new Body(
                    new Paragraph(
                        new ParagraphProperties(new ParagraphStyleId { Val = styleId }),
                        new Run(new Text("Header Text"))
                    ),
                    new Paragraph(
                        new Run(new Text("Paragraph Content"))
                    )
                )
            );
            mainPart.Document.Save();
        }

        stream.Position = 0;

        // Act
        var result = await parser.ParseAsync(stream, "test.docx");

        // Assert
        result.Should().NotBeNull();
        
        // Find heading node in hierarchy
        var headingNode = FindNode(result, DocumentNodeType.Heading);
        headingNode.Should().NotBeNull();
        headingNode!.Content.Should().Be("Header Text");
        headingNode.Level.Should().Be(expectedLevel);
    }

    private DocumentNode? FindNode(DocumentNode node, DocumentNodeType type)
    {
        if (node.NodeType == type) return node;
        foreach (var child in node.Children)
        {
            var found = FindNode(child, type);
            if (found != null) return found;
        }
        return null;
    }
}

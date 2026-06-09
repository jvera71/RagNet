using System.Text;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Text;
using Xunit;

namespace RagNet.Parsers.Text.Tests;

public class PlainTextDocumentParserTests
{
    [Fact]
    public async Task ParseAsync_SplitsBlocksAndDetectsHeadings()
    {
        // Arrange
        var text = "Introduction\n\nThis is the first paragraph with a sentence.\n\nThis is a second paragraph.";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var parser = new PlainTextDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "doc.txt");

        // Assert
        root.NodeType.Should().Be(DocumentNodeType.Document);
        root.Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.Section && n.Content == "Introduction");
        var section = root.Children.First(n => n.NodeType == DocumentNodeType.Section);
        section.Children.Should().HaveCount(2);
        section.Children.Should().OnlyContain(n => n.NodeType == DocumentNodeType.Paragraph);
    }

    [Fact]
    public async Task ParseAsync_EmptyDocument_ReturnsRootWithoutChildren()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(""));
        var parser = new PlainTextDocumentParser();

        var root = await parser.ParseAsync(stream, "empty.txt");

        root.NodeType.Should().Be(DocumentNodeType.Document);
        root.Children.Should().BeEmpty();
    }

    [Fact]
    public void SupportedExtensions_ContainsTxt()
    {
        new PlainTextDocumentParser().SupportedExtensions.Should().Contain(".txt");
    }
}

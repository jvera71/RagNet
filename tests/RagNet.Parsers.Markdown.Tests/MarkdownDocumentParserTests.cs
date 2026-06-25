using System.Text;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Markdown;
using Xunit;

namespace RagNet.Parsers.Markdown.Tests;

public class MarkdownDocumentParserTests
{
    [Fact]
    public async Task MarkdownParser_PreservesHeadingHierarchy()
    {
        // Arrange
        var markdown = """
            # Título Principal
            ## Sección 1
            Párrafo de la sección 1.
            ## Sección 2
            Párrafo de la sección 2.
            ### Subsección 2.1
            Contenido de la subsección.
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
        var parser = new MarkdownDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "test.md");

        // Assert
        root.NodeType.Should().Be(DocumentNodeType.Document);
        
        // This specific parser groups things under headers. 
        // According to the strategy document it should have 3 children: H1 + 2 sections
        root.Children.Should().HaveCount(3);
        root.Children[1].NodeType.Should().Be(DocumentNodeType.Section);
        root.Children[2].Children.Should().Contain(
            n => n.NodeType == DocumentNodeType.Section); // Subsección 2.1
    }

    [Fact]
    public async Task MarkdownParser_EmptyDocument_ReturnsRootNode()
    {
        // Arrange
        var markdown = "";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
        var parser = new MarkdownDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "empty.md");

        // Assert
        root.NodeType.Should().Be(DocumentNodeType.Document);
        root.Children.Should().BeEmpty();
    }

    [Fact]
    public async Task MarkdownParser_ExtractsListsAndItems()
    {
        // Arrange
        var markdown = """
            # Título
            - Elemento 1
            - Elemento 2
              - Subelemento 2.1
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
        var parser = new MarkdownDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "list.md");

        // Assert
        root.NodeType.Should().Be(DocumentNodeType.Document);
        
        // Find the Section node
        var section = root.Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.Section).Subject;
        
        // The section should contain a Heading and a List node
        section.Children.Should().HaveCount(2);
        section.Children[0].NodeType.Should().Be(DocumentNodeType.Heading);
        
        var listNode = section.Children[1];
        listNode.NodeType.Should().Be(DocumentNodeType.List);
        listNode.Children.Should().HaveCount(2);
        
        listNode.Children[0].NodeType.Should().Be(DocumentNodeType.ListItem);
        listNode.Children[0].Content.Should().Be("Elemento 1");
        
        listNode.Children[1].NodeType.Should().Be(DocumentNodeType.ListItem);
        listNode.Children[1].Content.Should().StartWith("Elemento 2");
        listNode.Children[1].Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.List);
    }

    [Fact]
    public async Task MarkdownParser_ExtractsQuotes()
    {
        // Arrange
        var markdown = """
            # Título
            > Esto es una cita.
            > Con múltiples líneas.
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
        var parser = new MarkdownDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "quote.md");

        // Assert
        var section = root.Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.Section).Subject;
        var quoteNode = section.Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.Quote).Subject;
        quoteNode.Content.Should().Contain("Esto es una cita.");
        quoteNode.Content.Should().Contain("Con múltiples líneas.");
    }

    [Fact]
    public async Task MarkdownParser_ExtractsTables()
    {
        // Arrange
        var markdown = """
            # Título
            | Encabezado 1 | Encabezado 2 |
            |--------------|--------------|
            | Celda 1.1    | Celda 1.2    |
            | Celda 2.1    | Celda 2.2    |
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
        var parser = new MarkdownDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "table.md");

        // Assert
        var section = root.Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.Section).Subject;
        var tableNode = section.Children.Should().ContainSingle(n => n.NodeType == DocumentNodeType.Table).Subject;
        tableNode.Content.Should().Contain("Celda 1.1 | Celda 1.2");
        tableNode.Content.Should().Contain("Celda 2.1 | Celda 2.2");
        tableNode.Children.Should().NotBeEmpty();
        tableNode.Children[0].NodeType.Should().Be(DocumentNodeType.TableRow);
    }
}

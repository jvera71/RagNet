using System.Text;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Text;
using Xunit;

namespace RagNet.Parsers.Text.Tests;

public class HtmlDocumentParserTests
{
    [Fact]
    public async Task ParseAsync_MapsHeadingsParagraphsAndIgnoresScripts()
    {
        // Arrange
        var html = """
            <html><head><style>.x{}</style></head>
            <body>
              <h1>Title</h1>
              <p>First paragraph.</p>
              <script>var ignored = 1;</script>
              <h2>Sub</h2>
              <ul><li>Item one</li><li>Item two</li></ul>
            </body></html>
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(html));
        var parser = new HtmlDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "page.html");

        // Assert
        root.NodeType.Should().Be(DocumentNodeType.Document);

        var allNodes = Flatten(root).ToList();
        allNodes.Should().Contain(n => n.NodeType == DocumentNodeType.Section && n.Content == "Title");
        allNodes.Should().Contain(n => n.NodeType == DocumentNodeType.Paragraph && n.Content == "First paragraph.");
        allNodes.Should().Contain(n => n.NodeType == DocumentNodeType.ListItem && n.Content == "Item one");
        allNodes.Should().NotContain(n => n.Content.Contains("ignored"));
    }

    [Fact]
    public async Task ParseAsync_ExtractsTables()
    {
        var html = "<body><table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table></body>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(html));
        var parser = new HtmlDocumentParser();

        var root = await parser.ParseAsync(stream, "t.html");

        var table = Flatten(root).Should().ContainSingle(n => n.NodeType == DocumentNodeType.Table).Subject;
        table.Content.Should().Contain("A | B");
        table.Content.Should().Contain("1 | 2");
    }

    private static IEnumerable<DocumentNode> Flatten(DocumentNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var descendant in Flatten(child))
            {
                yield return descendant;
            }
        }
    }
}

using System.Text;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Text;
using Xunit;

namespace RagNet.Parsers.Text.Tests;

public class CsvDocumentParserTests
{
    [Fact]
    public async Task ParseAsync_ProducesTableNode_WithAllRows()
    {
        // Arrange
        var csv = "name,age\nAlice,30\nBob,25";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var parser = new CsvDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "people.csv");

        // Assert
        var table = root.Children.Should().ContainSingle().Subject;
        table.NodeType.Should().Be(DocumentNodeType.Table);
        table.Content.Should().Contain("name | age");
        table.Content.Should().Contain("Alice | 30");
        table.Content.Should().Contain("Bob | 25");
    }

    [Fact]
    public async Task ParseAsync_HandlesQuotedFieldsWithCommas()
    {
        // Arrange
        var csv = "name,note\n\"Doe, John\",\"line1\nline2\"";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var parser = new CsvDocumentParser();

        // Act
        var root = await parser.ParseAsync(stream, "data.csv");

        // Assert
        var table = root.Children.Single();
        table.Content.Should().Contain("Doe, John");
    }

    [Fact]
    public async Task ParseAsync_EmptyFile_ReturnsRootWithoutChildren()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(""));
        var parser = new CsvDocumentParser();

        var root = await parser.ParseAsync(stream, "empty.csv");

        root.Children.Should().BeEmpty();
    }

    [Fact]
    public async Task ParseAsync_SlicesLargeCsv_AndRepeatsHeaders()
    {
        // Arrange
        var csv = "header1,header2\nrow1,1\nrow2,2\nrow3,3\nrow4,4";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var parser = new CsvDocumentParser(2);

        // Act
        var root = await parser.ParseAsync(stream, "large.csv");

        // Assert
        root.Children.Should().HaveCount(2);

        var firstTable = root.Children.ElementAt(0);
        firstTable.NodeType.Should().Be(DocumentNodeType.Table);
        firstTable.Content.Replace("\r\n", "\n").Should().Be("header1 | header2\nrow1 | 1\nrow2 | 2");
        firstTable.Metadata["chunkIndex"].Should().Be(1);

        var secondTable = root.Children.ElementAt(1);
        secondTable.NodeType.Should().Be(DocumentNodeType.Table);
        secondTable.Content.Replace("\r\n", "\n").Should().Be("header1 | header2\nrow3 | 3\nrow4 | 4");
        secondTable.Metadata["chunkIndex"].Should().Be(2);
    }
}

using FluentAssertions;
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
        // Arrange
        var parser = new PowerPointDocumentParser();
        using var stream = new MemoryStream(Array.Empty<byte>());

        // Act & Assert: an empty stream is not a valid PPTX package.
        await Assert.ThrowsAnyAsync<Exception>(async () => await parser.ParseAsync(stream, "deck.pptx"));
    }
}

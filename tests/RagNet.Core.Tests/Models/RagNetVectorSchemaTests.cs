using FluentAssertions;
using Microsoft.Extensions.VectorData;
using RagNet.Core.Models;
using Xunit;

namespace RagNet.Core.Tests.Models;

public class RagNetVectorSchemaTests
{
    [Theory]
    [InlineData(768)]
    [InlineData(1024)]
    [InlineData(3072)]
    public void CreateDocumentDefinition_UsesConfiguredDimension(int dimensions)
    {
        var definition = RagNetVectorSchema.CreateDocumentDefinition(dimensions);

        var vectorProperty = definition.Properties.OfType<VectorStoreVectorProperty>().Single();
        vectorProperty.Dimensions.Should().Be(dimensions);
        vectorProperty.Name.Should().Be("Vector");
    }

    [Fact]
    public void CreateDocumentDefinition_IncludesKeyAndDataProperties()
    {
        var definition = RagNetVectorSchema.CreateDocumentDefinition(1536);

        definition.Properties.OfType<VectorStoreKeyProperty>().Should().ContainSingle();
        definition.Properties.OfType<VectorStoreDataProperty>().Should().Contain(p => p.Name == "Content");
        definition.Properties.OfType<VectorStoreDataProperty>().Should().Contain(p => p.Name == "Keywords");
    }

    [Fact]
    public void CreateCacheDefinition_UsesConfiguredDimension()
    {
        var definition = RagNetVectorSchema.CreateCacheDefinition(512);

        var vectorProperty = definition.Properties.OfType<VectorStoreVectorProperty>().Single();
        vectorProperty.Dimensions.Should().Be(512);
        vectorProperty.Name.Should().Be("QueryVector");
    }
}

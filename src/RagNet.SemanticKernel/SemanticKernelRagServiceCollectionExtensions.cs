using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RagNet.Abstractions;
using RagNet.SemanticKernel.Options;

namespace RagNet.SemanticKernel;

/// <summary>
/// Extension methods for registering the Semantic Kernel RAG generator.
/// </summary>
public static class SemanticKernelRagServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="SemanticKernelRagGenerator"/> as the <see cref="IRagGenerator"/>.
    /// Requires a registered <see cref="Microsoft.SemanticKernel.Kernel"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional generator configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddSemanticKernelRagGenerator(
        this IServiceCollection services,
        Action<SemanticKernelGeneratorOptions>? configure = null)
    {
        services.AddOptions();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddTransient<SemanticKernelRagGenerator>();
        services.AddTransient<IRagGenerator>(sp => sp.GetRequiredService<SemanticKernelRagGenerator>());
        return services;
    }
}

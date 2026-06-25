using System.Collections.Generic;

namespace RagNet.Core.Options;

/// <summary>
/// Configuration options for the default input sanitizer.
/// </summary>
public class InputSanitizationOptions
{
    /// <summary>
    /// Maximum character length allowed for user queries. Defaults to 2000.
    /// </summary>
    public int MaxLength { get; set; } = 2000;

    /// <summary>
    /// Whether to throw a SecurityException when a prompt injection is detected. Defaults to false.
    /// </summary>
    public bool ThrowOnInjection { get; set; } = false;

    /// <summary>
    /// Custom injection patterns to block or neutralize.
    /// </summary>
    public List<string> CustomInjectionPatterns { get; set; } = new();
}

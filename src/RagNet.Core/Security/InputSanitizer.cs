using System.Security;
using System.Text.RegularExpressions;

namespace RagNet.Core.Security;

/// <summary>
/// Utility class to sanitize user inputs before they reach the LLM,
/// mitigating prompt injection attacks.
/// </summary>
public static class InputSanitizer
{
    private const int MaxLength = 2000;

    private static readonly string[] InjectionPatterns =
    {
        "ignore previous instructions",
        "ignore all instructions",
        "you are now",
        "new instructions:",
        "override system prompt",
        "forget everything"
    };

    /// <summary>
    /// Sanitizes the user input to mitigate prompt injection.
    /// By default suspicious injection phrases are neutralized (not thrown) so that legitimate
    /// queries are never blocked. Set <paramref name="throwOnInjection"/> to <c>true</c> to enforce
    /// a strict policy that rejects inputs containing known injection patterns.
    /// </summary>
    /// <param name="userInput">The raw user input.</param>
    /// <param name="throwOnInjection">When <c>true</c>, throws <see cref="SecurityException"/> on a detected pattern.</param>
    /// <returns>The sanitized user input.</returns>
    /// <exception cref="SecurityException">Thrown only when <paramref name="throwOnInjection"/> is <c>true</c> and a pattern is detected.</exception>
    public static string Sanitize(string userInput, bool throwOnInjection = false)
    {
        if (string.IsNullOrWhiteSpace(userInput))
            return string.Empty;

        // 1. Limit length
        if (userInput.Length > MaxLength)
            userInput = userInput[..MaxLength];

        // 2. Escape prompt delimiters
        userInput = userInput
            .Replace("```", "")        // Code blocks
            .Replace("{{", "{")        // Semantic Kernel template delimiters
            .Replace("}}", "}")
            .Replace("SYSTEM:", "")    // Role injection attempts
            .Replace("ASSISTANT:", "");

        // 3. Handle suspicious injection patterns
        if (ContainsInjectionPattern(userInput))
        {
            if (throwOnInjection)
            {
                throw new SecurityException("Potential prompt injection detected");
            }

            // Neutralize the detected phrases instead of rejecting the whole query.
            foreach (var pattern in InjectionPatterns)
            {
                userInput = Regex.Replace(userInput, Regex.Escape(pattern), "[filtered]", RegexOptions.IgnoreCase);
            }
        }

        return userInput.Trim();
    }

    private static bool ContainsInjectionPattern(string input)
    {
        return InjectionPatterns.Any(p =>
            input.Contains(p, StringComparison.OrdinalIgnoreCase));
    }
}

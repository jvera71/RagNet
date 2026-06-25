using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using RagNet.Abstractions;
using RagNet.Core.Options;

namespace RagNet.Core.Security;

/// <summary>
/// Default implementation of the <see cref="IInputSanitizer"/> interface.
/// Mitigates prompt injection attacks based on configurable rules.
/// </summary>
public class DefaultInputSanitizer : IInputSanitizer
{
    private static readonly string[] DefaultInjectionPatterns =
    {
        "ignore previous instructions",
        "ignore all instructions",
        "you are now",
        "new instructions:",
        "override system prompt",
        "forget everything"
    };

    private readonly InputSanitizationOptions _options;
    private readonly HashSet<string> _allPatterns;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultInputSanitizer"/> class.
    /// </summary>
    /// <param name="options">Configuration options.</param>
    public DefaultInputSanitizer(IOptions<InputSanitizationOptions> options)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _allPatterns = new HashSet<string>(DefaultInjectionPatterns, StringComparer.OrdinalIgnoreCase);
        
        if (_options.CustomInjectionPatterns != null)
        {
            foreach (var pattern in _options.CustomInjectionPatterns)
            {
                if (!string.IsNullOrWhiteSpace(pattern))
                {
                    _allPatterns.Add(pattern);
                }
            }
        }
    }

    /// <inheritdoc/>
    public string Sanitize(string userInput)
    {
        if (string.IsNullOrWhiteSpace(userInput))
            return string.Empty;

        // 1. Limit length
        int maxLength = Math.Max(1, _options.MaxLength);
        if (userInput.Length > maxLength)
        {
            userInput = userInput[..maxLength];
        }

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
            if (_options.ThrowOnInjection)
            {
                throw new SecurityException("Potential prompt injection detected");
            }

            // Neutralize the detected phrases instead of rejecting the whole query.
            foreach (var pattern in _allPatterns)
            {
                userInput = Regex.Replace(userInput, Regex.Escape(pattern), "[filtered]", RegexOptions.IgnoreCase);
            }
        }

        return userInput.Trim();
    }

    private bool ContainsInjectionPattern(string input)
    {
        return _allPatterns.Any(p =>
            input.Contains(p, StringComparison.OrdinalIgnoreCase));
    }
}

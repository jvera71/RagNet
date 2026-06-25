namespace RagNet.Abstractions;

/// <summary>
/// Defines a contract for sanitizing user queries before they are sent to the LLM.
/// Mitigates prompt injection attacks.
/// </summary>
public interface IInputSanitizer
{
    /// <summary>
    /// Sanitizes the raw user input.
    /// </summary>
    /// <param name="userInput">The raw query from the user.</param>
    /// <returns>The sanitized query.</returns>
    string Sanitize(string userInput);
}

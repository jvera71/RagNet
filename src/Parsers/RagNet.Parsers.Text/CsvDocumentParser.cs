using System.Text;
using RagNet.Abstractions;

namespace RagNet.Parsers.Text;

/// <summary>
/// Parser for CSV documents (.csv, .tsv).
/// Produces a single table node where each row is rendered as "cell | cell | ...".
/// Handles quoted fields (RFC-4180 style) with embedded delimiters, quotes and newlines.
/// </summary>
public class CsvDocumentParser : IDocumentParser
{
    /// <summary>
    /// Supported file extensions for this parser.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".csv", ".tsv" };

    /// <summary>
    /// Parses a CSV/TSV document from a stream and returns its hierarchical representation.
    /// </summary>
    /// <param name="documentStream">Stream of the source file.</param>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Root node of the document's hierarchical tree.</returns>
    public async Task<DocumentNode> ParseAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        using var reader = new StreamReader(documentStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(ct);

        char delimiter = Path.GetExtension(fileName).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
        var rows = ParseCsv(text, delimiter, ct);

        var rootNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Document,
            Content = fileName,
            Level = 0,
            Metadata = new Dictionary<string, object> { { "fileName", fileName } },
            Children = new List<DocumentNode>()
        };

        if (rows.Count == 0)
        {
            return rootNode;
        }

        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            sb.AppendLine(string.Join(" | ", row));
        }

        var tableNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Table,
            Content = sb.ToString().Trim(),
            Level = 1,
            Metadata = new Dictionary<string, object> { { "rowCount", rows.Count } },
            Children = new List<DocumentNode>()
        };

        ((List<DocumentNode>)rootNode.Children).Add(tableNode);
        return rootNode;
    }

    private static List<List<string>> ParseCsv(string text, char delimiter, CancellationToken ct)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            char c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++; // skip escaped quote
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                currentRow.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\r')
            {
                // ignore; handled by \n
            }
            else if (c == '\n')
            {
                currentRow.Add(field.ToString());
                field.Clear();
                if (currentRow.Any(v => !string.IsNullOrWhiteSpace(v)))
                {
                    rows.Add(currentRow);
                }
                currentRow = new List<string>();
            }
            else
            {
                field.Append(c);
            }
        }

        // Flush the last field/row if the file does not end with a newline.
        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            if (currentRow.Any(v => !string.IsNullOrWhiteSpace(v)))
            {
                rows.Add(currentRow);
            }
        }

        return rows;
    }
}

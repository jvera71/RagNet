using System;
using System.Collections.Generic;
using System.Text.Json;
using RagNet.Abstractions;

namespace RagNet.Core.Models;

/// <summary>
/// Default implementation of <see cref="IRagDocumentMapper{TRecord}"/> for <see cref="DefaultRagVectorRecord"/>.
/// </summary>
public class DefaultRagDocumentMapper : IRagDocumentMapper<DefaultRagVectorRecord>
{
    /// <inheritdoc/>
    public DefaultRagVectorRecord ToRecord(RagDocument doc)
    {
        doc.Metadata.TryGetValue("source", out var source);
        doc.Metadata.TryGetValue("section", out var section);
        doc.Metadata.TryGetValue("summary", out var summary);

        string keywords = string.Empty;
        if (doc.Metadata.TryGetValue("keywords", out var kwObj))
        {
            if (kwObj is string[] kwArray)
            {
                keywords = string.Join(", ", kwArray);
            }
            else if (kwObj is IEnumerable<string> kwEnum)
            {
                keywords = string.Join(", ", kwEnum);
            }
            else
            {
                keywords = kwObj.ToString() ?? string.Empty;
            }
        }

        string entitiesJson = string.Empty;
        if (doc.Metadata.TryGetValue("entities", out var entObj))
        {
            entitiesJson = JsonSerializer.Serialize(entObj);
        }

        string metadataJson = JsonSerializer.Serialize(doc.Metadata);

        return new DefaultRagVectorRecord
        {
            Id = doc.Id,
            Content = doc.Content,
            Source = source?.ToString() ?? string.Empty,
            Section = section?.ToString() ?? string.Empty,
            Keywords = keywords,
            Summary = summary?.ToString() ?? string.Empty,
            EntitiesJson = entitiesJson,
            MetadataJson = metadataJson,
            Vector = doc.Vector
        };
    }

    /// <inheritdoc/>
    public RagDocument FromRecord(DefaultRagVectorRecord record)
    {
        Dictionary<string, object> metadata = new();
        if (!string.IsNullOrEmpty(record.MetadataJson))
        {
            try
            {
                metadata = JsonSerializer.Deserialize<Dictionary<string, object>>(record.MetadataJson) ?? new();
            }
            catch
            {
                // Fallback on parsing error
            }
        }

        metadata["source"] = record.Source;
        metadata["section"] = record.Section;
        metadata["summary"] = record.Summary;

        if (!string.IsNullOrEmpty(record.Keywords))
        {
            metadata["keywords"] = record.Keywords.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        }

        if (!string.IsNullOrEmpty(record.EntitiesJson))
        {
            try
            {
                metadata["entities"] = JsonSerializer.Deserialize<string[]>(record.EntitiesJson) ?? Array.Empty<string>();
            }
            catch
            {
                // Fallback on parsing error
            }
        }

        return new RagDocument(
            Id: record.Id,
            Content: record.Content,
            Vector: record.Vector,
            Metadata: metadata
        );
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace SilverpineMods.CustomGrowables;

// Short-lived snapshot for a single bulk scan only. CIL's public single-item
// getter reads and parses the entire document each time. Match its pack/id
// checks here; individual editor loads and all writes still go through CIL.
internal sealed class GrowablePackIndex
{
    private readonly Dictionary<string, Lazy<Pack>> packs = new(StringComparer.OrdinalIgnoreCase);

    internal JToken? Find(string path, string packId, string itemId)
    {
        if (!packs.TryGetValue(path, out var entry))
            packs.Add(path, entry = CreateEntry(path));
        Pack pack = entry.Value;
        if (!string.Equals(pack.Id, packId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Source pack '{pack.Id}' no longer matches '{packId}:{itemId}'.");
        if (!pack.Items.TryGetValue(itemId, out var extension))
            throw new InvalidDataException($"Source item '{packId}:{itemId}' is missing from its registered pack.");
        return extension;
    }

    // Keep the closure on the cache-miss path, not on every item lookup.
    private static Lazy<Pack> CreateEntry(string path) => new(() => new Pack(path));

    private sealed class Pack
    {
        internal readonly string? Id;
        internal readonly Dictionary<string, JToken?> Items = new(StringComparer.OrdinalIgnoreCase);

        internal Pack(string path)
        {
            JObject doc = JObject.Parse(File.ReadAllText(path));
            Id = doc.GetValue("packId", StringComparison.OrdinalIgnoreCase)?.Value<string>();
            if (doc.GetValue("items", StringComparison.OrdinalIgnoreCase) is not JArray entries) return;
            foreach (var token in entries)
            {
                if (token is not JObject item || item.GetValue("id", StringComparison.OrdinalIgnoreCase) is not JValue id) continue;
                string? name = id.Value<string>();
                if (string.IsNullOrEmpty(name)) continue;
                var block = item.GetValue("growable", StringComparison.OrdinalIgnoreCase);
                Items.TryAdd(name!, block?.Type == JTokenType.Null ? null : block);
            }
        }
    }
}

#nullable enable
using System.Collections.Generic;
using System.Reflection;

namespace SilverpineMods.CustomGrowables;

// Silverpine logs an error even when Get*(key, fallback) is called with a
// default. Inspect key presence once per record, but use the native getters
// for present fields so its deferred "stored but never retrieved" check works.
internal readonly struct SavedGrowableFields
{
    private static readonly FieldInfo? StorageField = typeof(VersionSafeStorage)
        .GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic);
    private readonly VersionSafeStorage storage;
    private readonly Dictionary<string, object>? fields;

    internal SavedGrowableFields(VersionSafeStorage storage)
    {
        this.storage = storage;
        fields = StorageField?.GetValue(storage) as Dictionary<string, object>;
    }

    // If the game's private layout changes, retain its native fallback behavior.
    private bool Has<T>(string key) => fields == null || fields.TryGetValue(key, out var value) && value is T;
    internal string String(string key, string fallback) => Has<string>(key) ? storage.GetString(key, fallback) : fallback;
    internal int Int(string key, int fallback) => Has<int>(key) ? storage.GetInt(key, fallback) : fallback;
    internal float Float(string key, float fallback) => Has<float>(key) ? storage.GetFloat(key, fallback) : fallback;
    internal bool Bool(string key, bool fallback) => Has<bool>(key) ? storage.GetBool(key, fallback) : fallback;
}

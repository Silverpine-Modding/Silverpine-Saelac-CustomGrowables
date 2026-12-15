#nullable enable
using System;
using System.IO;
using SilverpineMods.CustomItemLoader;
namespace SilverpineMods.CustomGrowables;
/// <summary>CIL-specific rendered-model cache migration for add-ons; not the shared art library.</summary>
internal static class StageCacheMigration
{
    // Give the editor an immutable identity immediately, but don't touch disk
    // on browse/discard. The old slot is valid ONLY for the original model and
    // render settings, even if the user changes them before the first save.
    internal static void Prepare(GrowableStageDefinition stage, int index)
    {
        if (!string.IsNullOrEmpty(stage.cacheId)) return;
        string legacy = stage.CacheSuffix(index);
        stage.cacheId = Guid.NewGuid().ToString("N");
        if (!string.IsNullOrWhiteSpace(stage.model))
            stage.LegacyCache = (legacy, stage.CacheSuffix(index));
    }

    internal static string ReadSuffix(GrowableStageDefinition stage, int index)
    {
        string suffix = stage.CacheSuffix(index);
        return stage.LegacyCache is { } old && old.Target == suffix ? old.Source : suffix;
    }

    internal static void Migrate(string folder, string packId, string itemId, GrowableStageDefinition stage, int index)
    {
        Prepare(stage, index);
        if (stage.LegacyCache is not { } old) return;
        CopyGlbCache(folder, packId, itemId, old.Source, old.Target);
        stage.LegacyCache = null;
    }

    /// <summary>Reads both legacy and current CIL cache names without changing the cache.</summary>
    public static string GetReadableGlbCachePath(string folder, string packId, string itemId, string suffix) =>
        GlbCacheApi.GetReadableGlbCachePath(folder, packId, itemId, suffix);

    /// <summary>Preserves an old stage cache under a new immutable identity; leaves originals intact.</summary>
    public static void CopyGlbCache(string folder, string packId, string itemId, string oldSuffix, string newSuffix)
    {
        string source = GetReadableGlbCachePath(folder, packId, itemId, oldSuffix);
        if (!File.Exists(source)) return;
        string destination = CustomItemApi.GetGlbSpriteCachePath(folder, packId, itemId, newSuffix);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // Never replace an unrelated or already published cache.
        bool exists = File.Exists(destination);
        if (exists && !EqualFiles(source, destination)) throw new IOException("Stage cache identity collision.");
        string key = Path.ChangeExtension(source, ".key");
        string destinationKey = Path.ChangeExtension(destination, ".key");
        if (File.Exists(key)) CopyImmutable(key, destinationKey);
        if (!exists) CopyImmutable(source, destination);
    }

    private static bool EqualFiles(string source, string destination)
    {
        using var left = File.OpenRead(source);
        using var right = File.OpenRead(destination);
        if (left.Length != right.Length) return false;
        var a = new byte[8192]; var b = new byte[a.Length];
        using var reader = new BinaryReader(right);
        int read;
        while ((read = left.Read(a, 0, a.Length)) > 0)
            if (reader.Read(b, 0, read) != read || !a.AsSpan(0, read).SequenceEqual(b.AsSpan(0, read))) return false;
        return true;
    }

    private static void CopyImmutable(string source, string destination)
    {
        if (File.Exists(destination))
        {
            if (!EqualFiles(source, destination))
                throw new IOException("Stage cache identity collision.");
            return;
        }
        // Never publish a partial copy. A completed orphan key is accepted on retry.
        string temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(source, temporary);
            File.Move(temporary, destination);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

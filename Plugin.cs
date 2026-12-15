#nullable enable

using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Silverpine.ModdingTools;
using SilverpineMods.CustomItemLoader;
using System;
using System.IO;

namespace SilverpineMods.CustomGrowables;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInDependency(
    "renegadex.silverpine.customitemloader",
    "3.0.0")]
[BepInDependency(
    Silverpine.ModdingTools.Plugin.PluginGuid,
    "1.13.1")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid =
        "renegadex.silverpine.customgrowables";
    public const string PluginName = "Custom Growables";
    public const string PluginVersion = "1.9.1";

    internal static ManualLogSource Log { get; private set; } = null!;

    private void Awake()
    {
        Log = Logger;
        // Seed serialization is mandatory. Optional native activity hooks must
        // not prevent the editor or custom packs loading if a mod changes a site.
        var harmony = new Harmony(PluginGuid);
        harmony.CreateClassProcessor(typeof(GrowableItemComponentTypeSerializationPatch)).Patch();
        foreach (Type patch in new[]
        {
            typeof(NativeGrowableHarvestPatch), typeof(NativeSeedPlantPatch),
            typeof(NativeTimedCropMaturePatch), typeof(NativeCropMaturePatch)
        })
        {
            try { harmony.CreateClassProcessor(patch).Patch(); }
            catch (Exception error) { Logger.LogError($"Native skills hook {patch.Name} failed: {error}"); }
        }
        ModdingToolsMenu.RegisterSession(
            PluginGuid + ".growable-editor",
            "Growables Editor",
            (_, session) => GrowableEditorUI.Open(session),
            order: 320);
        Logger.LogInfo(
            "Registered Growables Editor with the Modding Tools main menu.");
        CustomItemApi.ItemRegistered += OnItemRegistered;
        CustomItemApi.WhenReady(items =>
        {
            GrowableRegistry.RegisterAll(items);
            Logger.LogInfo($"{PluginName} {PluginVersion}: registered {GrowableRegistry.Count} growables.");
        });
    }

    private static void OnItemRegistered(
        object? sender,
        CustomItemRegisteredEventArgs arguments)
    {
        if (!CustomItemApi.IsRegistrationComplete) return;
        // Retry only definitions waiting for this newly available product.
        GrowableRegistry.RegisterLate(arguments.Item);
    }

}

/// <summary>
/// Silverpine normally writes only Type.FullName for item components, which
/// Type.GetType cannot resolve from a plugin assembly. Write an
/// assembly-qualified name for this add-on's component while leaving every
/// native and third-party serializable on the original code path.
/// </summary>
[HarmonyPatch(
    typeof(TypeSerializationUtility),
    nameof(TypeSerializationUtility.SerializeWithType))]
internal static class GrowableItemComponentTypeSerializationPatch
{
    private static bool Prefix(
        ISerializable serializable,
        BinaryWriter binaryWriter)
    {
        if (serializable is not ItemComponent_CustomGrowableSeed)
            return true;

        Type type = serializable.GetType();
        binaryWriter.Write(
            type.FullName + ", " + type.Assembly.GetName().Name);
        serializable.Serialize(binaryWriter);
        return false;
    }
}

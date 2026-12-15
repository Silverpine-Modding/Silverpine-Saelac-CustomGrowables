#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace SilverpineMods.CustomGrowables;

public sealed class CustomGrowable :
    MonoBehaviour,
    ISerializableMonoBehavior,
    IInteractionHandler,
    INPCVisibleObject,
    INPCInteractable
{
    [SerializeField]
    private string growableId = "";

    private int stageIndex;
    private double stageProgress;
    private double pendingOfflineSeconds;
    private string? pendingOfflineTimestamp;
    private GrowableDefinition? cachedDefinition;
    private bool hasMatured;
    private ActionQueue? turnPublisher;
    private bool beingRemoved;
    private bool harvesting;
    private Quality seedQuality;
    private StageLight? stageLight;
    private QualityParticles? qualityParticles;
    private SpriteRenderer? plantRenderer;
    private YSorter? plantSorter;
    private GrowableStageDefinition? waitingForArt;

    public string InteractionName => "Harvest";

    internal void SetSeedQuality(Quality quality) => seedQuality = GrowableQuality.Normalize(quality);

    internal bool TryGetApiInfo(out GrowableInfo info)
    {
        info = null!;
        if (beingRemoved || !TryGetDefinition(out var definition) || gameObject == definition.Template) return false;
        info = ApiInfo(definition, stageIndex);
        return true;
    }

    private GrowableInfo ApiInfo(GrowableDefinition definition, int stage) =>
        new(gameObject, definition.QualifiedId, definition.DisplayName, GrowableKind.Custom,
            seedQuality, stage, definition.stages!.Count, definition.IsHarvestReady(stage), definition.perennial);

    internal void Configure(string qualifiedId)
    {
        growableId = qualifiedId;
        cachedDefinition = null;
        stageIndex = 0;
        stageProgress = 0f;
        seedQuality = Quality.Normal;
        pendingOfflineSeconds = 0;
        pendingOfflineTimestamp = null;
        beingRemoved = false;
        hasMatured = TryGetDefinition(out GrowableDefinition definition) &&
            definition.HasReachedMaturityStage(stageIndex);
        ApplyStage();
    }

    internal void RestoreInstance()
    {
        gameObject.hideFlags = HideFlags.None;
        ApplyStage();
    }

    internal void RefreshArt(string qualifiedId)
    {
        if (growableId.Equals(
                qualifiedId,
                StringComparison.OrdinalIgnoreCase))
            ApplyStage();
    }

    private void Start()
    {
        if (TryGetDefinition(out GrowableDefinition definition) && definition.HasReachedMaturityStage(stageIndex))
            hasMatured = true;
        TrySubscribeToTurns();
    }

    private void FixedUpdate()
    {
        if (beingRemoved || harvesting || SerializationManager.loadingSave ||
            !TryGetDefinition(out GrowableDefinition definition) || definition.IsHarvestReady(stageIndex))
            return;
        if (definition.Clock == GrowableClock.GameTurns)
        {
            // OnEnable/ApplyStage normally handles this. Only repair a replaced queue.
            if (turnPublisher != ActionQueue.Instance) TrySubscribeToTurns();
            return;
        }
        // Plant objects deserialize before WorldInfoManager restores the saved season.
        // Credit elapsed time once, only after the destination world is ready.
        if (pendingOfflineSeconds > 0 && (!ApplyPendingOfflineGrowth(definition) ||
            beingRemoved || definition.IsHarvestReady(stageIndex))) return;
        if (CanGrowNow(definition))
            Advance(definition, Time.fixedUnscaledDeltaTime);
    }

    private void OnEnable() => ApplyStage();

    private void OnDisable()
    {
        UnsubscribeFromTurns();
        StopWaitingForArt();
        stageLight?.Clear();
        qualityParticles?.Clear();
    }

    private void StopWaitingForArt()
    {
        if (plantRenderer != null) waitingForArt?.WaitingRenderers?.Remove(plantRenderer);
        waitingForArt = null;
    }

    private void UnsubscribeFromTurns()
    {
        if (turnPublisher != null)
            turnPublisher.OnPostProcessTurn -= OnPostProcessTurn;
        turnPublisher = null;
    }

    private void TrySubscribeToTurns()
    {
        if (beingRemoved || !isActiveAndEnabled || !TryGetDefinition(out GrowableDefinition current) ||
            current.Clock != GrowableClock.GameTurns || current.IsHarvestReady(stageIndex) || gameObject == current.Template)
        { UnsubscribeFromTurns(); return; }
        if (turnPublisher == ActionQueue.Instance) return;
        UnsubscribeFromTurns();
        if (ActionQueue.Instance == null) return;
        turnPublisher = ActionQueue.Instance;
        turnPublisher.OnPostProcessTurn += OnPostProcessTurn;
    }

    private void OnPostProcessTurn()
    {
        if (beingRemoved || harvesting || !isActiveAndEnabled || SerializationManager.loadingSave ||
            !TryGetDefinition(out GrowableDefinition definition) ||
            definition.Clock != GrowableClock.GameTurns ||
            definition.IsHarvestReady(stageIndex) ||
            !CanGrowNow(definition))
            return;
        Advance(definition, 1f);
    }

    private bool CanGrowNow(GrowableDefinition definition)
    {
        if (definition.GrowthSeasonMask == GrowthSeasons.All) return true;
        if (WorldInfoManager.Instance == null || DungeonGenerationManager.Instance == null) return false;
        return GrowthSeasons.Allows(definition.GrowthSeasonMask,
            (int)WorldInfoManager.Instance.GetSeasonFor(gameObject));
    }

    private bool ApplyPendingOfflineGrowth(GrowableDefinition definition)
    {
        if (pendingOfflineSeconds <= 0) return true;
        if (SerializationManager.loadingSave || WorldInfoManager.Instance == null || DungeonGenerationManager.Instance == null)
            return false;
        double elapsed = pendingOfflineSeconds;
        pendingOfflineSeconds = 0; pendingOfflineTimestamp = null;
        if (CanGrowNow(definition)) Advance(definition, elapsed, GrowableGrowthReason.OfflineCatchUp);
        return true;
    }

    private void Advance(GrowableDefinition definition, double amount, GrowableGrowthReason reason = GrowableGrowthReason.Growth)
    {
        int previousStage = stageIndex;
        if (GrowthProgress.Advance(definition, ref stageIndex, ref stageProgress, ref hasMatured, amount))
        {
            ApplyStage();
            if (GrowableApi.HasGrowthListeners && gameObject != definition.Template)
                GrowableApi.NotifyGrowth(ApiInfo(definition, previousStage), ApiInfo(definition, stageIndex), reason);
        }
    }

    private void ApplyStage()
    {
        if (!TryGetDefinition(out GrowableDefinition definition) ||
            definition.stages == null || definition.stages.Count == 0)
            return;
        stageIndex = Mathf.Clamp(stageIndex, 0, definition.stages.Count - 1);
        GrowableStageDefinition stage = definition.stages[stageIndex];
        if (definition.Template != null && gameObject != definition.Template)
        {
            Vector3 position = transform.position;
            position.z = definition.Template.transform.position.z;
            transform.position = position;
        }
        transform.localScale = Vector3.one * definition.scale * stage.scale;
        StopWaitingForArt();
        if (plantRenderer == null) plantRenderer = GetComponent<SpriteRenderer>();
        SpriteRenderer? renderer = plantRenderer;
        if (renderer != null)
        {
            renderer.sprite = stage.RuntimeSprite;
            if (!beingRemoved && isActiveAndEnabled && stage.WaitingRenderers != null && gameObject != definition.Template)
            {
                stage.WaitingRenderers.Add(renderer);
                waitingForArt = stage;
            }
        }
        if (!beingRemoved && isActiveAndEnabled && gameObject != definition.Template && stage.light?.enabled == true)
        {
            stageLight ??= new StageLight();
            try { stageLight.Apply(transform, stage.light); }
            catch (Exception error)
            {
                stageLight.Clear();
                Plugin.Log.LogWarning("Cannot display growable light: " + error.Message);
            }
        }
        else stageLight?.Clear();
        if (plantSorter == null) plantSorter = GetComponent<YSorter>();
        YSorter? sorter = plantSorter;
        if (renderer != null && sorter != null && gameObject.activeInHierarchy)
        {
            // OnEnable/restore can run before YSorter.Awake caches its renderer.
            // Match native tree sorting directly; keep YSorter for its normal
            // lifecycle without calling into its uninitialized private state.
            renderer.sortingOrder = Mathf.RoundToInt((0f - transform.position.y) * 10f) + sorter.offset;
        }
        if (!beingRemoved && isActiveAndEnabled && gameObject != definition.Template && seedQuality != Quality.Normal)
        {
            qualityParticles ??= new QualityParticles();
            qualityParticles.Apply(transform, seedQuality, stage.offsetX, stage.offsetY);
        }
        else qualityParticles?.Clear();
        if (isActiveAndEnabled) TrySubscribeToTurns();
    }

    public void Serialize(BinaryWriter binaryWriter)
    {
        if (TryGetDefinition(out GrowableDefinition pendingDefinition)) ApplyPendingOfflineGrowth(pendingDefinition);
        var storage = new VersionSafeStorage();
        storage.AddToStorage("growableId", growableId);
        storage.AddToStorage("seedQuality", (int)seedQuality);
        storage.AddToStorage("stageIndex", stageIndex);
        if (TryGetDefinition(out GrowableDefinition stageDefinition) && stageDefinition.stages != null &&
            stageIndex >= 0 && stageIndex < stageDefinition.stages.Count)
            storage.AddToStorage("stageId", stageDefinition.stages[stageIndex].cacheId ?? "");
        // Keep the existing save field/type for backwards compatibility. Rounding here
        // is sub-second for ordinary stages; accumulation in memory remains double.
        storage.AddToStorage("stageProgress", (float)Math.Min(float.MaxValue, stageProgress));
        storage.AddToStorage("hasMatured", hasMatured);
        storage.AddToStorage(
            "utcNow",
            pendingOfflineTimestamp ?? DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        storage.Serialize(binaryWriter);
    }

    public void Deserialize(BinaryReader binaryReader)
    {
        var storage = new VersionSafeStorage();
        storage.Deserialize(binaryReader);
        var fields = new SavedGrowableFields(storage);
        growableId = fields.String("growableId", growableId);
        SetSeedQuality((Quality)fields.Int("seedQuality", (int)Quality.Normal));
        cachedDefinition = null;
        pendingOfflineSeconds = 0;
        pendingOfflineTimestamp = null;
        beingRemoved = false; harvesting = false;
        stageIndex = fields.Int("stageIndex", 0);
        string savedStageId = fields.String("stageId", "");
        stageProgress = fields.Float("stageProgress", 0f);
        if (double.IsNaN(stageProgress) || double.IsInfinity(stageProgress) || stageProgress < 0)
            stageProgress = 0;
        bool resolved = TryGetDefinition(out GrowableDefinition definition);
        if (resolved)
        {
            var stages = definition.stages!;
            if (!string.IsNullOrEmpty(savedStageId))
                for (int i = 0; i < stages.Count; i++)
                    if (string.Equals(stages[i].cacheId, savedStageId, StringComparison.OrdinalIgnoreCase))
                    { stageIndex = i; break; }
            stageIndex = Mathf.Clamp(stageIndex, 0, stages.Count - 1);
            if (definition.IsHarvestReady(stageIndex)) stageProgress = 0;
        }
        hasMatured = fields.Bool("hasMatured", false) || resolved && definition.HasReachedMaturityStage(stageIndex);
        string savedUtc = fields.String("utcNow", "");

        if (resolved &&
            definition.Clock == GrowableClock.RealTimeHours &&
            !definition.IsHarvestReady(stageIndex) &&
            DateTime.TryParse(
                savedUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTime parsed))
        {
            pendingOfflineSeconds = Math.Max(
                0d,
                DateTime.UtcNow.Subtract(parsed.ToUniversalTime()).TotalSeconds);
            if (pendingOfflineSeconds > 0) pendingOfflineTimestamp = savedUtc;
        }
        ApplyStage();
    }

    public string GetNPCVisibleObjectDescription()
    {
        if (!TryGetDefinition(out GrowableDefinition definition))
            return "An unknown plant";
        string quality = seedQuality == Quality.Normal ? "" : $" ({seedQuality} quality)";
        if (definition.IsHarvestReady(stageIndex))
            return definition.perennial
                ? "A harvest-ready " +
                    definition.DisplayName.ToLowerInvariant() + quality
                : "A mature " + definition.DisplayName.ToLowerInvariant() + quality;
        if (hasMatured)
            return "A mature " + definition.DisplayName.ToLowerInvariant() + quality;
        if (stageIndex == 0)
            return "A " + definition.DisplayName.ToLowerInvariant() +
                " seedling" + quality;
        return "A growing " + definition.DisplayName.ToLowerInvariant() + quality;
    }

    public void OnInteract(GameObject sender)
    {
        if (this == null || !isActiveAndEnabled || beingRemoved || harvesting || SerializationManager.loadingSave ||
            !TryGetDefinition(out GrowableDefinition definition))
            return;

        if (!definition.IsHarvestReady(stageIndex))
        {
            DialogBox.Instance.DisplayTextNoDialog(
                "It's not ready to harvest yet. Destroy it?",
                new DialogOption("Yes", BeginDestroyInteraction),
                new DialogOption("No", null));
            return;
        }

        BeginPlantInteraction(destroy: false);
    }

    private void BeginDestroyInteraction() => BeginPlantInteraction(destroy: true);

    private void BeginPlantInteraction(bool destroy)
    {
        Player player = Player.Instance;
        if (this == null || !isActiveAndEnabled || beingRemoved || harvesting || player == null ||
            SerializationManager.loadingSave || !TryGetDefinition(out var definition) ||
            definition.IsHarvestReady(stageIndex) == destroy) return;
        Vector2Int position = transform.GetVector2IntPosition();
        bool ended = false;
        void Finish()
        {
            if (ended) return;
            ended = true;
            if (AudioPlayer.Instance != null) AudioPlayer.Instance.StopLoop(position);
        }
        void Complete()
        {
            if (ended) return;
            Finish();
            if (this == null || player == null || player != Player.Instance || SerializationManager.loadingSave ||
                transform.GetVector2IntPosition() != position) return;
            // A seedling may ripen while the destruction dialog/action is pending.
            if (destroy)
            {
                if (!definition.IsHarvestReady(stageIndex)) RemovePlant();
            }
            else HarvestInto(player.worldInventory.inventory);
        }
        AudioPlayer.Instance.PlayLoopAtPosition("sound_loop_shoveling", 1f, position);
        try { player.StartLongInteraction(Complete, definition.interactionTurns, null, Finish); }
        catch { Finish(); throw; }
    }

    private void HarvestInto(Inventory inventory)
    {
        if (this == null || !isActiveAndEnabled || beingRemoved || harvesting || inventory == null || SerializationManager.loadingSave ||
            !TryGetDefinition(out GrowableDefinition definition) ||
            !definition.IsHarvestReady(stageIndex))
            return;
        harvesting = true;
        try
        {
            GrowableInfo? harvestInfo = null;
            if (GrowableApi.HasHarvestListeners || GrowableApi.HasGrowthListeners) TryGetApiInfo(out harvestInfo!);
            // Resolve every output first. A missing/broken item must not consume the
            // crop or grant earlier outputs again on the next attempt.
            var results = new List<Item>();
            try
            {
                foreach (GrowableHarvestDefinition output in definition.harvest!)
                {
                    if (output.chance <= 0f || (output.chance < 1f && UnityEngine.Random.value >= output.chance)) continue;
                    int count = UnityEngine.Random.Range(output.minimum, output.maximum + 1);
                    for (int i = 0; i < count; i++)
                    {
                        if (!GrowableRegistry.TryCreateItem(output.item!, out Item item))
                            throw new InvalidOperationException("Cannot create harvest item '" + output.item + "'.");
                        GrowableQuality.ApplyHarvest(item, seedQuality, definition);
                        if (harvestInfo != null && GrowableApi.HasModifiers) GrowableApi.PrepareOutput(harvestInfo, inventory, item, results);
                        else results.Add(item);
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.Log.LogError($"Harvest of '{growableId}' was not consumed: {error}");
                return;
            }

            Vector2Int position = transform.GetVector2IntPosition();
            // Commit readiness before inventory events, which can invoke other mods.
            if (definition.regrowStage >= 0)
            {
                stageIndex = definition.regrowStage;
                stageProgress = 0;
                if (!definition.perennial) hasMatured = definition.HasReachedMaturityStage(stageIndex);
            }
            else PrepareForRemoval();

            var overflow = new List<Item>();
            var delivered = harvestInfo != null && GrowableApi.HasHarvestedListeners ? new List<Item>(results.Count) : null;
            foreach (Item item in results)
            {
                bool added;
                try { added = inventory.TryAddItem(item); }
                catch (Exception error)
                {
                    // Native TryAddItem can throw from a callback after inserting the item.
                    added = inventory.ContainsItem(item);
                    Plugin.Log.LogWarning("Harvest inventory callback failed: " + error.Message);
                }
                if (!added) overflow.Add(item);
                else
                {
                    delivered?.Add(item);
                    if (inventory.owner != null)
                    {
                        try { AnimationHelper.Instance.SpawnItemFloatingText(item, inventory.owner.transform); }
                        catch (Exception error) { Plugin.Log.LogWarning("Harvest text failed: " + error.Message); }
                    }
                }
            }
            try
            {
                if (overflow.Count > 0) HarvestOverflow.Deliver(overflow, position);
            }
            finally
            {
                try
                {
                    try { AnimationHelper.Instance.SpawnFadeDummy(gameObject); }
                    catch (Exception error) { Plugin.Log.LogWarning("Harvest visual failed: " + error.Message); }
                    if (beingRemoved) UnityEngine.Object.Destroy(gameObject);
                    else ApplyStage();
                }
                finally
                {
                    if (harvestInfo != null)
                    {
                        if (!beingRemoved && GrowableApi.HasGrowthListeners && TryGetApiInfo(out var after))
                            GrowableApi.NotifyGrowth(harvestInfo, after, GrowableGrowthReason.Regrowth);
                        if (delivered != null) GrowableApi.NotifyHarvested(harvestInfo, inventory, delivered, overflow);
                    }
                }
            }
        }
        finally { harvesting = false; }
    }

    internal void PrepareForRemoval()
    {
        beingRemoved = true;
        StopWaitingForArt();
        UnsubscribeFromTurns();
        stageLight?.Clear();
        qualityParticles?.Clear();
    }

    private void RemovePlant()
    {
        if (this == null || !isActiveAndEnabled || beingRemoved || harvesting)
            return;
        PrepareForRemoval();
        try { AnimationHelper.Instance.SpawnFadeDummy(gameObject); }
        finally { UnityEngine.Object.Destroy(gameObject); }
    }

    public string GetNPCFunctionCallQuestion(NeuralNPC neuralNPC)
    {
        string name = TryGetDefinition(out GrowableDefinition definition)
            ? definition.DisplayName.ToLowerInvariant()
            : "plant";
        return "In this excerpt, did " + neuralNPC.GetFinalName() +
            " harvest the " + name + "?";
    }

    public string GetNPCFunctionCallAPIName(NeuralNPC neuralNPC)
    {
        string name = TryGetDefinition(out GrowableDefinition definition)
            ? definition.DisplayName
            : "plant";
        return "harvest_" + name.ToLowerInvariant().Replace(" ", "_");
    }

    public bool IsNPCInteractableActive(
        NeuralNPC neuralNPC,
        string conversation)
    {
        return this != null && isActiveAndEnabled && !beingRemoved && !harvesting && TryGetDefinition(out GrowableDefinition definition) &&
            definition.IsHarvestReady(stageIndex) &&
            conversation.ContainsAnyWordIgnoreCase(
                definition.DisplayName,
                definition.DisplayName + "s");
    }

    public bool IsNPCInteractableAPIActive(NeuralNPC neuralNPC)
    {
        return this != null && isActiveAndEnabled && !beingRemoved && !harvesting && TryGetDefinition(out GrowableDefinition definition) &&
            definition.IsHarvestReady(stageIndex);
    }

    public Task OnNPCInteract(NeuralNPC neuralNPC)
    {
        if (neuralNPC != null && IsNPCInteractableAPIActive(neuralNPC))
        {
            WorldInventory? target = neuralNPC.GetComponent<WorldInventory>();
            if (target != null) HarvestInto(target.inventory);
        }
        return Task.CompletedTask;
    }

    public bool ShouldPathOneWay() => false;

    private bool TryGetDefinition(out GrowableDefinition definition)
    {
        if (cachedDefinition != null)
        {
            definition = cachedDefinition;
            return true;
        }
        if (!GrowableRegistry.TryGet(growableId, out definition)) return false;
        cachedDefinition = definition;
        return true;
    }
}

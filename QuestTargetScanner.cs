using System;
using System.Collections.Generic;
using System.Diagnostics;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Quests;
using EFT.UI.Screens;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TacticalPins
{
    internal sealed class QuestTargetScanner
    {
        private const int MaxZoneScanAttempts = 3;
        private const float ZoneRetrySeconds = 15f;
        private const float ZonePrepareIntervalSeconds = 0.25f;

        private readonly Action<string> logDebug;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;
        private readonly List<MarkerTarget> targets = new List<MarkerTarget>();
        private readonly Dictionary<string, List<TriggerWithId>> triggersById =
            new Dictionary<string, List<TriggerWithId>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Vector3> zoneCenters =
            new Dictionary<string, Vector3>(StringComparer.Ordinal);
        private readonly HashSet<int> scannedScenes = new HashSet<int>();
        private readonly Dictionary<string, string> wantedItems =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> ownedQuestItems =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly List<(string name, int index)> questExits =
            new List<(string, int)>();
        private readonly HashSet<string> reportedCategoryConditions =
            new HashSet<string>(StringComparer.Ordinal);
        private int zoneWorldId;
        private int zoneScanAttempts;
        private float nextZoneScanAt;
        private float nextZonePrepareAt;
        private bool warnedZoneFailure;
        private bool warnedThisRaid;
        private bool warnedUiFailure;
        private bool warnedPlayerStateFailure;
        private bool warnedInventoryFailure;
        private Camera cachedCamera;

        public QuestTargetScanner(
            Action<string> logDebug,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            this.logDebug = logDebug;
            this.logInfo = logInfo;
            this.logWarning = logWarning;
        }

        public IReadOnlyList<MarkerTarget> Targets => targets;

        public bool InRaid
        {
            get
            {
                if (!Singleton<GameWorld>.Instantiated)
                    return false;
                GameWorld world = Singleton<GameWorld>.Instance;
                if (world == null || world is HideoutGameWorld)
                    return false;
                AbstractGame game = Singleton<AbstractGame>.Instance;
                if (game == null || game.Status != GameStatus.Started)
                    return false;
                Player player = world.MainPlayer;
                return player != null && player.IsYourPlayer;
            }
        }

        public Camera Camera => getGameCamera();

        public bool InBattleUi
        {
            get
            {
                try
                {
                    return EftScreenManager.Instance.CheckCurrentScreen(EEftScreenType.BattleUI);
                }
                catch (Exception ex)
                {
                    if (!warnedUiFailure)
                    {
                        warnedUiFailure = true;
                        logWarning("Could not check the current game screen (" + ex.GetType().Name + ": " + ex.Message + ").");
                    }

                    return false;
                }
            }
        }

        public bool ShouldShowMarkers
        {
            get
            {
                GameWorld world = Singleton<GameWorld>.Instantiated
                    ? Singleton<GameWorld>.Instance
                    : null;
                Player player = world?.MainPlayer;
                if (player == null || player.PointOfView != EPointOfView.FirstPerson)
                    return false;

                try
                {
                    if (player.HealthController == null || !player.HealthController.IsAlive)
                        return false;
                    if (!InBattleUi)
                        return false;
                    if (player.HandsController is Player.FirearmController firearms
                        && firearms.IsAiming
                        && player.ProceduralWeaponAnimation?.CurrentScope?.IsOptic == true)
                        return false;
                }
                catch (Exception ex)
                {
                    if (!warnedPlayerStateFailure)
                    {
                        warnedPlayerStateFailure = true;
                        logWarning("Could not check player state for markers (" + ex.GetType().Name + ": " + ex.Message + ").");
                    }

                    return false;
                }

                return true;
            }
        }

        public void Clear()
        {
            ClearTargets();
            reportedCategoryConditions.Clear();
            warnedThisRaid = false;
            warnedUiFailure = false;
            warnedPlayerStateFailure = false;
            warnedInventoryFailure = false;
            cachedCamera = null;
        }

        public void ClearTargets()
        {
            targets.Clear();
            wantedItems.Clear();
            questExits.Clear();
        }

        public void Refresh()
        {
            var previousTargets = new List<MarkerTarget>(targets);
            targets.Clear();
            wantedItems.Clear();
            questExits.Clear();
            try
            {
                GameWorld world = Singleton<GameWorld>.Instance;
                Player player = world?.MainPlayer;
                if (player == null)
                {
                    targets.AddRange(previousTargets);
                    return;
                }

                if (player.Side != EPlayerSide.Savage)
                {
                    addQuestObjectives(world, player);
                    addQuestItems(world, player);
                }

                addExtracts(world, player);
            }
            catch (Exception ex)
            {
                targets.Clear();
                targets.AddRange(previousTargets);
                if (!warnedThisRaid)
                {
                    warnedThisRaid = true;
                    logWarning("Quest and extraction scan failed this raid ("
                        + ex.GetType().Name + ": " + ex.Message + ").");
                }
            }
        }

        private void addQuestObjectives(GameWorld world, Player player)
        {
            QuestController questController = player.QuestController as QuestController;
            if (questController?.Quests == null)
                return;

            updateZones(world);
            scanOwnedQuestItems(player);

            foreach (Quest quest in questController.Quests)
            {
                if (quest?.QuestStatus != EQuestStatus.Started
                    && quest?.QuestStatus != EQuestStatus.AvailableForFinish)
                    continue;
                if (quest.Conditions == null
                    || !quest.Conditions.TryGetValue(EQuestStatus.AvailableForFinish, out ConditionCollection conditions)
                    || conditions == null)
                    continue;

                string label = quest.Template?.Name ?? "Quest";
                foreach (Condition condition in conditions)
                    addCondition(quest, condition, label);
            }
        }

        // Quest items live in their own raid and stash containers, not in the regular inventory.
        private void scanOwnedQuestItems(Player player)
        {
            ownedQuestItems.Clear();
            try
            {
                Inventory inventory = player.InventoryController?.Inventory;
                if (inventory == null)
                    return;
                var items = new Il2CppSystem.Collections.Generic.List<Item>();
                inventory.GetPlayerItemsNonAlloc(items, EPlayerItems.QuestItems);
                foreach (Item item in items)
                {
                    if (item != null)
                        ownedQuestItems.Add(item.StringTemplateId);
                }
            }
            catch (Exception ex)
            {
                if (!warnedInventoryFailure)
                {
                    warnedInventoryFailure = true;
                    logWarning("Could not read held quest items (" + ex.GetType().Name + ": " + ex.Message + ").");
                }
            }
        }

        private void addCondition(Quest quest, Condition condition, string label)
        {
            if (condition == null)
                return;
            try
            {
                if (!quest.CheckVisibilityStatus(condition) || isDone(quest, condition))
                    return;

                switch (condition)
                {
                    case ConditionLeaveItemAtLocation leave:
                        addZones(condition, leave.zoneIds, label, "plant");
                        break;
                    case ConditionPlaceBeacon beacon:
                        addZones(condition, beacon.zoneIds, label, "beacon");
                        break;
                    case ConditionZone zone:
                        addZones(condition, zone.zoneIds, label, "zone");
                        break;
                    case ConditionLaunchFlare flare:
                        addZone(condition, flare.zoneID, label, "flare");
                        break;
                    case ConditionVisitPlace visit:
                        addZone(condition, visit.target, label, "zone");
                        break;
                    case ConditionInZone inZone:
                        if (inZone.zoneIds != null)
                        {
                            foreach (string id in inZone.zoneIds)
                                addZone(condition, id, label, "zone");
                        }
                        break;
                    case ConditionExitName exit:
                        addExit(condition, exit.exitName, label);
                        break;
                    case ConditionFindItem find:
                        if (find.target == null)
                            break;
                        if (find.TargetIsCategory)
                        {
                            if (reportedCategoryConditions.Add(condition.id.ToString()))
                                logDebug("'" + label + "' wants an item category; no world marker for that.");
                            break;
                        }
                        if (isAlreadyFound(quest, find))
                            break;
                        foreach (string template in find.target)
                        {
                            if (string.IsNullOrEmpty(template))
                                continue;
                            if (wantedItems.TryGetValue(template, out string existing))
                            {
                                if (existing != label && !existing.Contains(label))
                                    wantedItems[template] = existing + " / " + label;
                            }
                            else
                            {
                                wantedItems.Add(template, label);
                            }
                        }
                        break;
                    case ConditionCounterCreator counter:
                        if (counter.Conditions != null)
                        {
                            foreach (Condition nested in counter.Conditions)
                                addCondition(quest, nested, label);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                logDebug("Skipped a condition of '" + label + "': " + ex.Message);
            }
        }

        private static bool isDone(Quest quest, Condition condition)
        {
            if (condition.IsNecessary && quest.CompletedConditions != null
                && !quest.CompletedConditions.Contains(condition))
                return false;
            return quest.IsConditionDone(condition);
        }

        // The profile does not keep find-item completion, so a find condition reads as open
        // again once its item is handed over. Infer it from held items and related objectives.
        private bool isAlreadyFound(Quest quest, ConditionFindItem find)
        {
            foreach (string template in find.target)
            {
                if (!string.IsNullOrEmpty(template) && ownedQuestItems.Contains(template))
                    return true;
            }

            if (quest.QuestStatus == EQuestStatus.AvailableForFinish && find.IsNecessary)
                return true;

            foreach (Condition other in quest.Conditions[EQuestStatus.AvailableForFinish])
            {
                if (other == null || other is ConditionFindItem)
                    continue;
                if ((usesItemOf(other, find) || isParentOf(other, find)) && isDone(quest, other))
                    return true;
            }
            return false;
        }

        private static bool usesItemOf(Condition condition, ConditionFindItem find)
        {
            foreach (string template in find.target)
            {
                if (string.IsNullOrEmpty(template))
                    continue;
                if (condition is ConditionCompletableItem inspect && inspect.target == template)
                    return true;
                if (condition is ConditionMultipleTargets multiple && multiple.target != null)
                {
                    foreach (string target in multiple.target)
                    {
                        if (target == template)
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool isParentOf(Condition condition, Condition child)
        {
            if (condition.ChildConditions == null)
                return false;
            string childId = child.id.ToString();
            foreach (Condition candidate in condition.ChildConditions)
            {
                if (candidate != null && candidate.id.ToString() == childId)
                    return true;
            }
            return false;
        }

        private void addZones(Condition condition, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray zoneIds, string label, string kind)
        {
            if (zoneIds == null)
                return;
            foreach (string zoneId in zoneIds)
                addZone(condition, zoneId, label, kind);
        }

        private void addZone(Condition condition, string zoneId, string label, string kind)
        {
            if (string.IsNullOrEmpty(zoneId)
                || !tryGetZoneCenter(zoneId, out Vector3 position))
                return;

            targets.Add(new MarkerTarget
            {
                Id = "z:" + condition.id + ":" + zoneId,
                Position = position,
                Label = label,
                Kind = kind,
                Quest = true,
            });
        }

        private void addExit(Condition condition, string exitName, string label)
        {
            if (string.IsNullOrEmpty(exitName))
                return;
            var controller = Singleton<GameWorld>.Instance?.ExfiltrationController;
            if (controller?.ExfiltrationPoints == null)
                return;

            foreach (ExfiltrationPoint point in controller.ExfiltrationPoints)
            {
                if (point == null || point.Settings == null || point.Settings.Name != exitName)
                    continue;
                questExits.Add((exitName, targets.Count));
                targets.Add(new MarkerTarget
                {
                    Id = "x:" + condition.id + ":" + exitName,
                    Position = boundsFor(point).center,
                    Label = label,
                    Kind = "exit",
                    Quest = true,
                });
            }
        }

        private void addExtracts(GameWorld world, Player player)
        {
            var controller = world.ExfiltrationController;
            if (controller == null || player.Profile == null || controller.IsMyPlayerBanned())
                return;

            if (player.Side == EPlayerSide.Savage)
            {
                addScavExtracts(
                    controller.ScavExfiltrationPoints,
                    controller.GetScavSecretExits(),
                    player.ProfileId);
                return;
            }

            ExfiltrationPoint[] eligible = controller.EligiblePoints(player.Profile);
            if (eligible != null)
            {
                foreach (ExfiltrationPoint point in eligible)
                    addExtract(point);
            }
            ExfiltrationPoint[] secret = controller.SecretEligiblePoints();
            if (secret != null)
            {
                foreach (ExfiltrationPoint point in secret)
                    addExtract(point);
            }
        }

        private void addScavExtracts(
            ScavExfiltrationPoint[] claimed,
            ExfiltrationPoint[] secret,
            string profileId)
        {
            if (claimed != null)
            {
                foreach (ScavExfiltrationPoint point in claimed)
                {
                    if (point == null || point.EligibleIds == null
                        || !point.EligibleIds.Contains(profileId))
                        continue;
                    addExtract(point);
                }
            }

            if (secret != null)
            {
                foreach (ExfiltrationPoint point in secret)
                    addExtract(point);
            }
        }

        private void addExtract(ExfiltrationPoint point)
        {
            if (point == null || point.Settings == null || string.IsNullOrEmpty(point.Settings.Name))
                return;
            string state = stateOf(point);
            if (state == null)
                return;

            string name = point.Settings.Name;
            bool matchedQuest = false;
            for (int i = 0; i < questExits.Count; i++)
            {
                if (questExits[i].name != name)
                    continue;
                MarkerTarget quest = targets[questExits[i].index];
                quest.State = state;
                targets[questExits[i].index] = quest;
                matchedQuest = true;
            }
            if (matchedQuest)
                return;

            targets.Add(new MarkerTarget
            {
                Id = "e:" + name,
                Position = boundsFor(point).center,
                Label = name.Localized(),
                Kind = "extract",
                State = state,
            });
        }

        private static string stateOf(ExfiltrationPoint point)
        {
            EExfiltrationStatus status = point.Status;
            if (status == EExfiltrationStatus.Countdown)
                return "countdown";
            if (isRolled(point) && point.Settings.Chance < 100f)
                return "locked";
            switch (status)
            {
                case EExfiltrationStatus.RegularMode:
                case EExfiltrationStatus.AwaitsManualActivation:
                    return needsScav(point) ? "locked" : "open";
                case EExfiltrationStatus.UncompleteRequirements:
                case EExfiltrationStatus.Pending:
                    return "locked";
                default:
                    return null;
            }
        }

        private static bool isRolled(ExfiltrationPoint point)
        {
            return !(point is ScavExfiltrationPoint) || point is SharedExfiltrationPoint;
        }

        private static bool needsScav(ExfiltrationPoint point)
        {
            ExfiltrationRequirement[] requirements = point.Requirements;
            if (requirements == null)
                return false;
            foreach (ExfiltrationRequirement requirement in requirements)
            {
                if (requirement != null && requirement.Requirement == ERequirementState.ScavCooperation)
                    return true;
            }
            return false;
        }

        private void addQuestItems(GameWorld world, Player player)
        {
            if (wantedItems.Count == 0 || world.LootItems == null)
                return;
            string profileId = player.ProfileId;
            for (int i = 0; i < world.LootItems.Count; i++)
            {
                LootItem loot = world.LootItems.GetByIndex(i);
                if (loot == null || loot.Item == null || !loot.Item.QuestItem)
                    continue;
                if (!loot.IsValidForProfile(profileId))
                    continue;
                if (loot.TemplateId == null || !wantedItems.TryGetValue(loot.TemplateId, out string label))
                    continue;

                targets.Add(new MarkerTarget
                {
                    Id = "i:" + loot.ItemId,
                    Position = loot.transform.position,
                    Label = label,
                    Kind = "item",
                    Quest = true,
                });
            }
        }

        // Searching the whole map can stall the game for seconds, so do it behind the loading
        // screen. If that window is missed, the search runs as soon as the raid has started.
        public void PrepareZones()
        {
            float now = Time.unscaledTime;
            if (now < nextZonePrepareAt)
                return;
            nextZonePrepareAt = now + ZonePrepareIntervalSeconds;

            try
            {
                GameWorld world = Singleton<GameWorld>.Instantiated
                    ? Singleton<GameWorld>.Instance
                    : null;
                if (world == null || world is HideoutGameWorld)
                {
                    if (zoneWorldId != 0)
                        resetZones(0);
                    return;
                }

                Player player = world.MainPlayer;
                if (player == null || player.Side == EPlayerSide.Savage)
                    return;

                AbstractGame game = Singleton<AbstractGame>.Instance;
                bool started = game != null && game.Status == GameStatus.Started;
                if (!started || zoneScanAttempts == 0 || world.GetInstanceID() != zoneWorldId)
                    updateZones(world);
            }
            catch (Exception ex)
            {
                if (!warnedZoneFailure)
                {
                    warnedZoneFailure = true;
                    logWarning("Could not prepare quest zones (" + ex.GetType().Name + ": " + ex.Message + ").");
                }
            }
        }

        private void resetZones(int worldId)
        {
            zoneWorldId = worldId;
            triggersById.Clear();
            zoneCenters.Clear();
            scannedScenes.Clear();
            zoneScanAttempts = 0;
            nextZoneScanAt = 0f;
            warnedZoneFailure = false;
        }

        private void updateZones(GameWorld world)
        {
            int worldId = world.GetInstanceID();
            if (worldId != zoneWorldId)
                resetZones(worldId);

            if (triggersById.Count == 0
                && zoneScanAttempts < MaxZoneScanAttempts
                && Time.unscaledTime >= nextZoneScanAt)
                scanAllZones();
            else
                scanNewScenes();
        }

        private void scanAllZones()
        {
            zoneScanAttempts++;
            nextZoneScanAt = Time.unscaledTime + ZoneRetrySeconds;

            long start = Stopwatch.GetTimestamp();
            var triggers = UnityEngine.Object.FindObjectsByType<TriggerWithId>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            double searchMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            foreach (TriggerWithId trigger in triggers)
                addTrigger(trigger);

            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded)
                    scannedScenes.Add(scene.GetHashCode());
            }

            logInfo("Zone scan found " + triggersById.Count + " trigger ids in "
                + scannedScenes.Count + " scenes (attempt " + zoneScanAttempts + ", search "
                + searchMs.ToString("F0") + " ms, total "
                + Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F0") + " ms).");
        }

        private void scanNewScenes()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !scannedScenes.Add(scene.GetHashCode()))
                    continue;

                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    if (root == null)
                        continue;
                    foreach (TriggerWithId trigger in root.GetComponentsInChildren<TriggerWithId>(true))
                        addTrigger(trigger);
                }
            }
        }

        private void addTrigger(TriggerWithId trigger)
        {
            if (trigger == null)
                return;
            string id = trigger.Id;
            if (string.IsNullOrEmpty(id))
                return;
            if (!triggersById.TryGetValue(id, out List<TriggerWithId> triggers))
            {
                triggers = new List<TriggerWithId>();
                triggersById.Add(id, triggers);
            }

            triggers.Add(trigger);
            zoneCenters.Remove(id);
        }

        // Bounds are read on first use because colliders may still be inactive during loading.
        private bool tryGetZoneCenter(string zoneId, out Vector3 center)
        {
            if (zoneCenters.TryGetValue(zoneId, out center))
                return true;
            if (!triggersById.TryGetValue(zoneId, out List<TriggerWithId> triggers))
                return false;

            bool found = false;
            Bounds combined = default;
            foreach (TriggerWithId trigger in triggers)
            {
                if (trigger == null)
                    continue;
                Bounds bounds = boundsFor(trigger);
                if (found)
                    combined.Encapsulate(bounds);
                else
                    combined = bounds;
                found = true;
            }

            if (!found)
                return false;
            center = combined.center;
            zoneCenters.Add(zoneId, center);
            return true;
        }

        private static Bounds boundsFor(Component trigger)
        {
            var bounds = new Bounds(trigger.transform.position, Vector3.zero);
            if (!trigger.gameObject.activeInHierarchy)
                return bounds;
            foreach (Collider collider in trigger.GetComponents<Collider>())
            {
                if (collider != null && collider.enabled)
                    bounds.Encapsulate(collider.bounds);
            }
            return bounds;
        }

        private Camera getGameCamera()
        {
            if (cachedCamera != null && cachedCamera.isActiveAndEnabled)
            {
                if (cachedCamera.name == "FPS Camera")
                    return cachedCamera;

                Camera[] activeCameras = Camera.allCameras;
                for (int i = 0; i < activeCameras.Length; i++)
                {
                    Camera candidate = activeCameras[i];
                    if (candidate != null && candidate.isActiveAndEnabled
                        && candidate.name == "FPS Camera")
                    {
                        cachedCamera = candidate;
                        return candidate;
                    }
                }

                return cachedCamera;
            }

            Camera[] cameras = Camera.allCameras;
            for (int i = 0; i < cameras.Length; i++)
            {
                Camera candidate = cameras[i];
                if (candidate != null && candidate.isActiveAndEnabled
                    && candidate.name == "FPS Camera")
                {
                    cachedCamera = candidate;
                    return candidate;
                }
            }

            Camera mainCamera = UnityEngine.Camera.main;
            if (mainCamera != null && mainCamera.isActiveAndEnabled)
            {
                cachedCamera = mainCamera;
                return mainCamera;
            }

            if (CameraManager.Exist)
            {
                Camera managerCamera = CameraManager.Instance?.Camera;
                if (managerCamera != null && managerCamera.isActiveAndEnabled)
                {
                    cachedCamera = managerCamera;
                    return managerCamera;
                }
            }

            for (int i = 0; i < cameras.Length; i++)
            {
                Camera candidate = cameras[i];
                if (candidate != null && candidate.isActiveAndEnabled)
                {
                    cachedCamera = candidate;
                    return candidate;
                }
            }

            cachedCamera = null;
            return null;
        }
    }
}

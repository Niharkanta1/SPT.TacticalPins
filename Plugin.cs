using System.Collections.Generic;
using System.Diagnostics;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace TacticalPins
{
    internal enum MarkerDuration
    {
        FiveSeconds,
        TenSeconds,
        Always,
    }

    internal enum MarkerNameDuration
    {
        FiveSeconds,
        TenSeconds,
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class TacticalPinsPlugin : BasePlugin
    {
        public const string PluginGuid = "com.maschine.TacticalPins";
        public const string PluginName = "TacticalPins";
        public const string PluginVersion = "1.5.0";

        private ConfigEntry<KeyboardShortcut> toggleKey;
        private ConfigEntry<MarkerDuration> markerDuration;
        private ConfigEntry<bool> showUiIcons;
        private ConfigEntry<bool> showWorldBeams;
        private ConfigEntry<float> uiMaxDistance;
        private ConfigEntry<float> uiOpacity;
        private ConfigEntry<float> uiSize;
        private ConfigEntry<Color> taskPinColor;
        private ConfigEntry<Color> extractionPinColor;
        private ConfigEntry<Color> whitePinColor;
        private ConfigEntry<MarkerNameDuration> markerNameDuration;
        private QuestTargetScanner scanner;
        private MarkerTargetSelector selector;
        private MarkerWorld worldMarkers;
        private MarkerHud hud;
        private IReadOnlyList<MarkerTarget> selectedTargets;
        private MarkerDuration activeDuration;
        private bool showing;
        private float hideAt;
        private float namesVisibleUntil;
        private float lastTogglePressAt = -1f;
        private float nextScan;
        private int processedFrame = -1;

        private const float DoubleTapWindowSeconds = 0.35f;
        private const double SlowSetupMilliseconds = 50d;

        public override void Load()
        {
            ClassInjector.RegisterTypeInIl2Cpp<MarkerHud>();

            toggleKey = Config.Bind(
                "General",
                "Toggle key",
                new KeyboardShortcut(KeyCode.F9),
                "Show quest and extraction markers during a raid.");
            markerDuration = Config.Bind(
                "Display",
                "Marker duration",
                MarkerDuration.FiveSeconds,
                "Choose how long markers stay visible. In Always mode, press the toggle key to hide them.");
            showUiIcons = Config.Bind(
                "Display",
                "Show screen icons",
                true,
                "Show the pin icon and distance on screen.");
            showWorldBeams = Config.Bind(
                "Display",
                "Show world beams",
                true,
                "Show the colored 3D marker beams in the game world.");
            uiMaxDistance = Config.Bind(
                "Display",
                "Screen icon max distance (m)",
                100f,
                new ConfigDescription(
                    "Only show screen pins and their labels within this distance.",
                    new AcceptableValueRange<float>(1f, 1000f)));
            uiOpacity = Config.Bind(
                "Display",
                "Screen icon opacity (%)",
                50f,
                new ConfigDescription(
                    "Opacity of screen pins and their labels.",
                    new AcceptableValueRange<float>(0f, 100f)));
            uiSize = Config.Bind(
                "Display",
                "Screen icon size (%)",
                50f,
                new ConfigDescription(
                    "Size of screen pins and their text relative to the original size.",
                    new AcceptableValueRange<float>(20f, 200f)));
            taskPinColor = Config.Bind(
                "Display",
                "Task pin color",
                new Color(1f, 0.78f, 0.24f, 1f),
                "Color used for quest task pins.");
            extractionPinColor = Config.Bind(
                "Display",
                "Extraction pin color",
                new Color(0.25f, 0.95f, 0.58f, 1f),
                "Color used for extraction pins.");
            whitePinColor = Config.Bind(
                "Display",
                "White pin and text color",
                Color.white,
                "Neutral pin and screen-label color.");
            markerNameDuration = Config.Bind(
                "Display",
                "Name reveal duration",
                MarkerNameDuration.FiveSeconds,
                "Duration for showing task or extraction names after a double press.");

            scanner = new QuestTargetScanner(Log.LogDebug, Log.LogInfo, Log.LogWarning);
            selector = new MarkerTargetSelector();
            Application.onBeforeRender += updateMarkers;
            Application.quitting += dispose;
            Log.LogInfo("Loaded. Press the configured toggle key to show quest and extraction markers.");
        }

        private void updateMarkers()
        {
            if (processedFrame == Time.frameCount)
                return;
            processedFrame = Time.frameCount;

            scanner.PrepareZones();

            bool togglePressed = toggleKey.Value.IsDown();
            float now = Time.unscaledTime;
            bool doubleTap = togglePressed
                && lastTogglePressAt >= 0f
                && now - lastTogglePressAt <= DoubleTapWindowSeconds;
            if (togglePressed)
                lastTogglePressAt = now;

            if (!showing && !togglePressed)
                return;

            if (!scanner.InRaid)
            {
                stopShowing(true);
                return;
            }

            if (togglePressed)
            {
                if (!scanner.InBattleUi)
                    return;

                if (doubleTap && showing)
                {
                    namesVisibleUntil = now + nameDurationSeconds(markerNameDuration.Value);
                    if (activeDuration != MarkerDuration.Always)
                        hideAt = now + durationSeconds(activeDuration);
                }
                else if (showing
                    && activeDuration == MarkerDuration.Always
                    && markerDuration.Value == MarkerDuration.Always)
                {
                    stopShowing(false);
                    return;
                }

                showing = true;
                activeDuration = markerDuration.Value;
                hideAt = Time.unscaledTime + durationSeconds(activeDuration);
                nextScan = 0f;
                if (worldMarkers == null)
                    worldMarkers = new MarkerWorld();
            }

            if (!showing)
                return;

            if (!scanner.InRaid
                || (activeDuration != MarkerDuration.Always && Time.unscaledTime >= hideAt))
            {
                stopShowing(false);
                return;
            }

            long setupStart = Stopwatch.GetTimestamp();
            if (Time.unscaledTime >= nextScan)
            {
                scanner.Refresh();
                Camera scanCamera = scanner.Camera;
                Vector3 origin = scanCamera != null ? scanCamera.transform.position : Vector3.zero;
                selectedTargets = selector.Select(scanner.Targets, origin);
                worldMarkers.SetTargets(selectedTargets);
                hud?.SetTargets(selectedTargets);
                nextScan = Time.unscaledTime + 2f;
            }

            if (showUiIcons.Value && hud == null)
            {
                hud = MarkerHud.Create();
                if (selectedTargets != null)
                    hud.SetTargets(selectedTargets);
            }

            double setupMs = Stopwatch.GetElapsedTime(setupStart).TotalMilliseconds;
            if (setupMs >= SlowSetupMilliseconds)
                Log.LogInfo("Marker refresh took " + setupMs.ToString("F0") + " ms.");

            Camera camera = scanner.Camera;
            bool canShow = scanner.ShouldShowMarkers && camera != null;
            worldMarkers.SetVisible(canShow && showWorldBeams.Value);
            hud?.SetVisible(canShow && showUiIcons.Value);
            if (canShow)
            {
                if (showWorldBeams.Value)
                    worldMarkers.Update();
                if (showUiIcons.Value)
                {
                    hud?.Configure(
                        uiMaxDistance.Value,
                        uiOpacity.Value,
                        uiSize.Value,
                        taskPinColor.Value,
                        extractionPinColor.Value,
                        whitePinColor.Value,
                        now < namesVisibleUntil);
                    hud?.SetCamera(camera);
                }
            }
        }

        private void stopShowing(bool clearScanner)
        {
            showing = false;
            namesVisibleUntil = 0f;
            worldMarkers?.SetVisible(false);
            hud?.SetVisible(false);
            if (clearScanner)
                scanner.Clear();
            else
                scanner.ClearTargets();
        }

        private static float durationSeconds(MarkerDuration duration)
        {
            switch (duration)
            {
                case MarkerDuration.FiveSeconds:
                    return 5f;
                case MarkerDuration.TenSeconds:
                    return 10f;
                default:
                    return float.PositiveInfinity;
            }
        }

        private static float nameDurationSeconds(MarkerNameDuration duration)
        {
            return duration == MarkerNameDuration.TenSeconds ? 10f : 5f;
        }

        private void dispose()
        {
            Application.onBeforeRender -= updateMarkers;
            Application.quitting -= dispose;
            worldMarkers?.Dispose();
            hud?.Dispose();
            scanner?.Clear();
        }
    }
}

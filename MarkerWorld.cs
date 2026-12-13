using System;
using System.Collections.Generic;
using UnityEngine;

namespace TacticalPins
{
    internal sealed class MarkerWorld : IDisposable
    {
        private const float BeamHeight = 30f;
        private const float BeamWidth = 0.12f;

        private readonly Dictionary<string, MarkerVisual> visuals =
            new Dictionary<string, MarkerVisual>(StringComparer.Ordinal);
        private readonly List<string> staleIds = new List<string>();
        private readonly GameObject root;
        private readonly Material beamMaterial;
        private bool visible;

        public MarkerWorld()
        {
            root = new GameObject("TacticalPins World Markers");
            UnityEngine.Object.DontDestroyOnLoad(root);

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");
            if (shader == null)
                throw new InvalidOperationException("TacticalPins could not find a built-in shader for marker beams.");

            beamMaterial = new Material(shader);
            beamMaterial.color = Color.white;
        }

        public void SetTargets(IReadOnlyList<MarkerTarget> targets)
        {
            staleIds.Clear();
            foreach (string id in visuals.Keys)
                staleIds.Add(id);

            for (int i = 0; i < targets.Count; i++)
            {
                MarkerTarget target = targets[i];
                if (!visuals.TryGetValue(target.Id, out MarkerVisual visual))
                {
                    visual = createVisual(target);
                    visuals.Add(target.Id, visual);
                }

                visual.Target = target;
                Color color = MarkerPalette.ColorFor(target);
                visual.Line.startColor = color;
                color.a = 0.18f;
                visual.Line.endColor = color;
                visual.Line.enabled = visible;
                staleIds.Remove(target.Id);
            }

            for (int i = 0; i < staleIds.Count; i++)
            {
                string id = staleIds[i];
                UnityEngine.Object.Destroy(visuals[id].Line.gameObject);
                visuals.Remove(id);
            }
        }

        public void SetVisible(bool value)
        {
            if (visible == value)
                return;

            visible = value;
            foreach (MarkerVisual visual in visuals.Values)
                visual.Line.enabled = value;
        }

        public void Update()
        {
            foreach (MarkerVisual visual in visuals.Values)
            {
                Vector3 start = MarkerPalette.DisplayPosition(visual.Target);
                visual.Line.SetPosition(0, start);
                visual.Line.SetPosition(1, start + Vector3.up * BeamHeight);
            }
        }

        public void Clear()
        {
            foreach (MarkerVisual visual in visuals.Values)
                UnityEngine.Object.Destroy(visual.Line.gameObject);
            visuals.Clear();
            SetVisible(false);
        }

        public void Dispose()
        {
            Clear();
            UnityEngine.Object.Destroy(beamMaterial);
            UnityEngine.Object.Destroy(root);
        }

        private MarkerVisual createVisual(MarkerTarget target)
        {
            var markerObject = new GameObject("TacticalPins Beam");
            markerObject.transform.SetParent(root.transform, false);

            LineRenderer line = markerObject.AddComponent<LineRenderer>();
            if (line == null)
                throw new InvalidOperationException("Unity did not create the TacticalPins beam renderer.");

            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = BeamWidth;
            line.endWidth = BeamWidth;
            line.material = beamMaterial;
            line.startColor = MarkerPalette.ColorFor(target);
            Color endColor = line.startColor;
            endColor.a = 0.18f;
            line.endColor = endColor;
            line.enabled = visible;

            return new MarkerVisual(line, target);
        }

        private sealed class MarkerVisual
        {
            public readonly LineRenderer Line;
            public MarkerTarget Target;

            public MarkerVisual(LineRenderer line, MarkerTarget target)
            {
                Line = line;
                Target = target;
            }
        }
    }
}

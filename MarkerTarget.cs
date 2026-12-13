using UnityEngine;

namespace TacticalPins
{
    internal static class MarkerPalette
    {
        public const float ElevationOffset = 3f;

        public static bool IsExtraction(MarkerTarget target)
        {
            return !target.Quest || target.Kind == "exit";
        }

        public static Vector3 DisplayPosition(MarkerTarget target)
        {
            return target.Position
                + (IsExtraction(target) ? Vector3.up * ElevationOffset : Vector3.zero);
        }

        public static Color ColorFor(MarkerTarget target)
        {
            if (target.Quest && target.Kind != "exit")
                return new Color(1f, 0.78f, 0.24f);

            switch (target.State)
            {
                case "open":
                    return new Color(0.25f, 0.95f, 0.58f);
                case "countdown":
                    return new Color(1f, 0.62f, 0.2f);
                default:
                    return new Color(0.78f, 0.8f, 0.84f);
            }
        }
    }

    internal struct MarkerTarget
    {
        public string Id;
        public Vector3 Position;
        public string Label;
        public string Kind;
        public string State;
        public bool Quest;
    }
}

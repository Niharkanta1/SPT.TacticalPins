using System.Collections.Generic;
using UnityEngine;

namespace TacticalPins
{
    internal sealed class MarkerTargetSelector
    {
        private const int MaxQuestMarkers = 16;
        private const float DuplicateRadiusSquared = 1f;

        private readonly List<Candidate> candidates = new List<Candidate>();
        private readonly List<MarkerTarget> selected = new List<MarkerTarget>();

        public IReadOnlyList<MarkerTarget> Select(
            IReadOnlyList<MarkerTarget> targets,
            Vector3 origin)
        {
            candidates.Clear();
            for (int i = 0; i < targets.Count; i++)
            {
                MarkerTarget target = targets[i];
                candidates.Add(new Candidate(
                    target,
                    Vector3.Distance(origin, target.Position)));
            }

            candidates.Sort((left, right) => left.Distance.CompareTo(right.Distance));
            selected.Clear();

            for (int i = 0; i < candidates.Count; i++)
            {
                MarkerTarget target = candidates[i].Target;
                if (!target.Quest)
                    selected.Add(target);
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                MarkerTarget target = candidates[i].Target;
                if (target.Kind == "exit"
                    && !hasNearbyMarker(target.Position))
                {
                    selected.Add(target);
                }
            }

            int questCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                MarkerTarget target = candidates[i].Target;
                if (target.Quest
                    && target.Kind != "exit"
                    && questCount < MaxQuestMarkers
                    && !hasNearbyMarker(target.Position))
                {
                    selected.Add(target);
                    questCount++;
                }
            }

            selected.Sort((left, right) =>
                Vector3.Distance(origin, left.Position).CompareTo(
                    Vector3.Distance(origin, right.Position)));
            return selected;
        }

        private bool hasNearbyMarker(Vector3 position)
        {
            for (int i = 0; i < selected.Count; i++)
            {
                if ((selected[i].Position - position).sqrMagnitude <= DuplicateRadiusSquared)
                    return true;
            }

            return false;
        }

        private readonly struct Candidate
        {
            public readonly MarkerTarget Target;
            public readonly float Distance;

            public Candidate(MarkerTarget target, float distance)
            {
                Target = target;
                Distance = distance;
            }
        }
    }
}

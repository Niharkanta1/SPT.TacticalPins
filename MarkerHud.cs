using System;
using System.Collections.Generic;
using UnityEngine;

namespace TacticalPins
{
    internal sealed class MarkerHud : MonoBehaviour, IDisposable
    {
        private const float SafeLeft = 24f;
        private const float SafeRight = 132f;
        private const float SafeBottom = 28f;
        private const float SafeTop = 40f;
        private const float DistanceRefreshSeconds = 0.5f;
        private const float PinWidth = 24f;
        private const float PinHeight = 30f;
        private const float EdgeSpacing = 42f;
        private const float HorizontalEdgeSpacing = 138f;

        private static readonly Vector2[] edgeFallbackOffsets =
        {
            new Vector2(0f, 42f),
            new Vector2(0f, -42f),
            new Vector2(0f, 84f),
            new Vector2(0f, -84f),
            new Vector2(138f, 0f),
            new Vector2(-138f, 0f),
            new Vector2(138f, 42f),
            new Vector2(-138f, 42f),
            new Vector2(138f, -42f),
            new Vector2(-138f, -42f),
            new Vector2(0f, 126f),
            new Vector2(0f, -126f),
        };

        private static readonly Comparison<Projection> nearestFirst =
            compareProjections;

        private readonly Dictionary<string, MarkerVisual> visuals =
            new Dictionary<string, MarkerVisual>(StringComparer.Ordinal);
        private readonly List<MarkerVisual> orderedVisuals = new List<MarkerVisual>();
        private readonly List<Projection> projections = new List<Projection>();
        private readonly List<string> staleIds = new List<string>();
        private readonly List<Rect> occupiedRects = new List<Rect>();
        private readonly GUIContent measureContent = new GUIContent();

        private Camera camera;
        private Texture2D iconTexture;
        private GUIStyle distanceStyle;
        private int styleFontSize;
        private bool visible;
        private bool showNames;
        private float maxDisplayDistance = 100f;
        private float opacity = 0.5f;
        private float sizePercent = 50f;
        private Color taskColor = new Color(1f, 0.78f, 0.24f, 1f);
        private Color extractionColor = new Color(0.25f, 0.95f, 0.58f, 1f);
        private Color whiteColor = Color.white;
        private float nextDistanceRefresh;

        public MarkerHud(IntPtr ptr) : base(ptr) { }

        public static MarkerHud Create()
        {
            var root = new GameObject("TacticalPins HUD");
            UnityEngine.Object.DontDestroyOnLoad(root);
            return root.AddComponent<MarkerHud>();
        }

        public void SetTargets(IReadOnlyList<MarkerTarget> targets)
        {
            staleIds.Clear();
            foreach (string id in visuals.Keys)
                staleIds.Add(id);

            orderedVisuals.Clear();
            for (int i = 0; i < targets.Count; i++)
            {
                MarkerTarget target = targets[i];
                if (!visuals.TryGetValue(target.Id, out MarkerVisual visual))
                {
                    visual = new MarkerVisual(target);
                    visuals.Add(target.Id, visual);
                }

                visual.Target = target;
                orderedVisuals.Add(visual);
                staleIds.Remove(target.Id);
            }

            for (int i = 0; i < staleIds.Count; i++)
                visuals.Remove(staleIds[i]);

            nextDistanceRefresh = 0f;
        }

        public void SetVisible(bool value)
        {
            visible = value;
        }

        public void SetCamera(Camera activeCamera)
        {
            camera = activeCamera;
        }

        public void Configure(
            float displayDistance,
            float opacityPercent,
            float markerSizePercent,
            Color questColor,
            Color exitColor,
            Color neutralColor,
            bool displayNames)
        {
            maxDisplayDistance = Mathf.Max(0f, displayDistance);
            opacity = Mathf.Clamp01(opacityPercent / 100f);
            sizePercent = Mathf.Max(1f, markerSizePercent);
            taskColor = questColor;
            extractionColor = exitColor;
            whiteColor = neutralColor;
            showNames = displayNames;
        }

        public void Clear()
        {
            visuals.Clear();
            orderedVisuals.Clear();
            projections.Clear();
            occupiedRects.Clear();
            SetVisible(false);
        }

        public void Dispose()
        {
            Clear();
            if (iconTexture != null)
                UnityEngine.Object.Destroy(iconTexture);
            if (gameObject != null)
                UnityEngine.Object.Destroy(gameObject);
        }

        private void Awake()
        {
            iconTexture = createPinTexture();
            iconTexture.filterMode = FilterMode.Bilinear;
        }

        private void OnGUI()
        {
            if (!visible || camera == null || !camera.isActiveAndEnabled || orderedVisuals.Count == 0)
                return;
            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;

            float scale = Mathf.Max(0.1f, sizePercent / 100f * Screen.height / 1080f);
            int fontSize = Mathf.Max(1, Mathf.RoundToInt(16f * scale));
            ensureStyle(fontSize);
            Rect safeBounds = getSafeBounds();
            Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            Vector3 cameraPosition = camera.transform.position;
            bool refreshDistances = Time.unscaledTime >= nextDistanceRefresh;
            if (refreshDistances)
                nextDistanceRefresh = Time.unscaledTime + DistanceRefreshSeconds;

            projections.Clear();
            for (int i = 0; i < orderedVisuals.Count; i++)
            {
                MarkerVisual visual = orderedVisuals[i];
                Vector3 worldPosition = MarkerPalette.DisplayPosition(visual.Target);
                Vector3 viewportPoint = camera.WorldToViewportPoint(worldPosition);
                Vector2 screenPoint = viewportToScreen(viewportPoint);
                bool onScreen = viewportPoint.z > 0f
                    && viewportPoint.x >= 0f
                    && viewportPoint.x <= 1f
                    && viewportPoint.y >= 0f
                    && viewportPoint.y <= 1f
                    && isFinite(screenPoint.x)
                    && isFinite(screenPoint.y)
                    && safeBounds.Contains(screenPoint);
                Vector2 direction = onScreen
                    ? Vector2.zero
                    : getDirection(camera, worldPosition, viewportPoint, screenPoint, screenCenter);

                float distance = Vector3.Distance(cameraPosition, visual.Target.Position);
                if (distance > maxDisplayDistance)
                    continue;
                if (refreshDistances
                    || visual.DistanceSize == Vector2.zero
                    || visual.NamesShown != showNames)
                {
                    updateDistance(visual, distance, showNames);
                }

                projections.Add(new Projection(
                    visual,
                    screenPoint,
                    screenPoint,
                    direction,
                    onScreen,
                    distance));
            }

            projections.Sort(nearestFirst);
            occupiedRects.Clear();
            for (int i = 0; i < projections.Count; i++)
            {
                Projection projection = projections[i];
                if (projection.OnScreen)
                    occupiedRects.Add(pinBounds(projection.ScreenPoint, scale));
            }

            for (int i = 0; i < projections.Count; i++)
            {
                Projection projection = projections[i];
                if (projection.OnScreen)
                    continue;

                Vector2 edgePoint = getEdgePoint(
                    screenCenter,
                    projection.Direction,
                    safeBounds,
                    out EdgeSide edge);
                projection.DrawPoint = findOpenPosition(
                    edgePoint,
                    safeBounds,
                    edge,
                    scale);
                projections[i] = projection;
            }

            for (int i = 0; i < projections.Count; i++)
                drawPin(projections[i], scale);

            occupiedRects.Clear();
            for (int i = 0; i < projections.Count; i++)
            {
                Projection projection = projections[i];
                Rect labelRect = findLabelPosition(
                    projection.DrawPoint,
                    projection.Visual.DistanceSize,
                    safeBounds,
                    scale);
                drawDistance(projection.Visual.DistanceText, labelRect, scale);
            }
        }

        private void ensureStyle(int fontSize)
        {
            if (distanceStyle != null && styleFontSize == fontSize)
                return;

            styleFontSize = fontSize;
            distanceStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = fontSize,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                richText = false,
                wordWrap = false,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
            };

            foreach (MarkerVisual visual in visuals.Values)
                visual.DistanceSize = measureDistance(visual.DistanceText);
        }

        private void updateDistance(MarkerVisual visual, float distance, bool displayName)
        {
            string text = displayText(
                Mathf.RoundToInt(distance),
                visual.Target.Label,
                displayName);
            if (visual.DistanceText == text && visual.DistanceSize != Vector2.zero)
            {
                visual.NamesShown = displayName;
                return;
            }

            visual.DistanceText = text;
            visual.NamesShown = displayName;
            visual.DistanceSize = measureDistance(text);
        }

        private Vector2 measureDistance(string text)
        {
            measureContent.text = text;
            Vector2 size = distanceStyle.CalcSize(measureContent);
            return new Vector2(Mathf.Ceil(size.x), Mathf.Ceil(size.y));
        }

        private void drawPin(Projection projection, float scale)
        {
            Vector2 point = projection.DrawPoint;
            float width = PinWidth * scale;
            float height = PinHeight * scale;
            var rect = new Rect(
                point.x - width * 0.5f,
                point.y - height * 0.96f,
                width,
                height);

            Matrix4x4 originalMatrix = GUI.matrix;
            Color originalColor = GUI.color;
            if (!projection.OnScreen)
            {
                float angle = Mathf.Atan2(
                    projection.Direction.x,
                    projection.Direction.y) * Mathf.Rad2Deg;
                GUIUtility.RotateAroundPivot(angle, point);
            }

            GUI.color = withAlpha(colorFor(projection.Visual.Target), opacity);
            GUI.DrawTexture(rect, iconTexture, ScaleMode.ScaleToFit, true);
            GUI.matrix = originalMatrix;
            GUI.color = originalColor;
        }

        private void drawDistance(string text, Rect rect, float scale)
        {
            Color originalColor = distanceStyle.normal.textColor;
            Color originalGuiColor = GUI.color;
            float pixel = Mathf.Max(1f, scale);
            distanceStyle.normal.textColor = new Color(0f, 0f, 0f, 0.9f);
            GUI.color = withAlpha(whiteColor, opacity);
            GUI.Label(new Rect(rect.x - pixel, rect.y, rect.width, rect.height), text, distanceStyle);
            GUI.Label(new Rect(rect.x + pixel, rect.y, rect.width, rect.height), text, distanceStyle);
            GUI.Label(new Rect(rect.x, rect.y - pixel, rect.width, rect.height), text, distanceStyle);
            GUI.Label(new Rect(rect.x, rect.y + pixel, rect.width, rect.height), text, distanceStyle);
            distanceStyle.normal.textColor = Color.white;
            GUI.Label(rect, text, distanceStyle);
            distanceStyle.normal.textColor = originalColor;
            GUI.color = originalGuiColor;
        }

        private Vector2 findOpenPosition(
            Vector2 desired,
            Rect safeBounds,
            EdgeSide edge,
            float scale)
        {
            if (tryPlace(desired, safeBounds, scale, out Vector2 position))
                return position;

            for (int step = 1; step <= 12; step++)
            {
                float offset = (edge == EdgeSide.Left || edge == EdgeSide.Right
                    ? EdgeSpacing
                    : HorizontalEdgeSpacing) * scale * step;
                Vector2 tangent = edge == EdgeSide.Left || edge == EdgeSide.Right
                    ? Vector2.up
                    : Vector2.right;
                if (tryPlace(desired + tangent * offset, safeBounds, scale, out position))
                    return position;
                if (tryPlace(desired - tangent * offset, safeBounds, scale, out position))
                    return position;
            }

            for (int i = 0; i < edgeFallbackOffsets.Length; i++)
            {
                if (tryPlace(
                    desired + edgeFallbackOffsets[i] * scale,
                    safeBounds,
                    scale,
                    out position))
                {
                    return position;
                }
            }

            position = placeAtClamped(desired, safeBounds, scale);
            occupiedRects.Add(pinBounds(position, scale));
            return position;
        }

        private bool tryPlace(
            Vector2 desired,
            Rect safeBounds,
            float scale,
            out Vector2 position)
        {
            position = placeAtClamped(desired, safeBounds, scale);
            Rect bounds = pinBounds(position, scale);
            for (int i = 0; i < occupiedRects.Count; i++)
            {
                if (bounds.Overlaps(occupiedRects[i]))
                    return false;
            }

            occupiedRects.Add(bounds);
            return true;
        }

        private Rect findLabelPosition(
            Vector2 pinPoint,
            Vector2 labelSize,
            Rect safeBounds,
            float scale)
        {
            float gap = 14f * scale;
            Rect right = new Rect(
                pinPoint.x + gap,
                pinPoint.y - labelSize.y * 0.5f,
                labelSize.x,
                labelSize.y);
            if (tryPlaceLabel(right, safeBounds, out Rect position))
                return position;

            Rect left = new Rect(
                pinPoint.x - gap - labelSize.x,
                pinPoint.y - labelSize.y * 0.5f,
                labelSize.x,
                labelSize.y);
            if (tryPlaceLabel(left, safeBounds, out position))
                return position;

            float step = labelSize.y + 4f * scale;
            for (int i = 1; i <= 10; i++)
            {
                if (tryPlaceLabel(
                    new Rect(right.x, right.y - step * i, right.width, right.height),
                    safeBounds,
                    out position))
                    return position;
                if (tryPlaceLabel(
                    new Rect(right.x, right.y + step * i, right.width, right.height),
                    safeBounds,
                    out position))
                    return position;
                if (tryPlaceLabel(
                    new Rect(left.x, left.y - step * i, left.width, left.height),
                    safeBounds,
                    out position))
                    return position;
                if (tryPlaceLabel(
                    new Rect(left.x, left.y + step * i, left.width, left.height),
                    safeBounds,
                    out position))
                    return position;
            }

            position = clampRect(right, safeBounds);
            occupiedRects.Add(position);
            return position;
        }

        private bool tryPlaceLabel(Rect desired, Rect safeBounds, out Rect position)
        {
            position = clampRect(desired, safeBounds);
            for (int i = 0; i < occupiedRects.Count; i++)
            {
                if (position.Overlaps(occupiedRects[i]))
                    return false;
            }

            occupiedRects.Add(position);
            return true;
        }

        private static Rect clampRect(Rect rect, Rect bounds)
        {
            float maxX = Mathf.Max(bounds.xMin, bounds.xMax - rect.width);
            float maxY = Mathf.Max(bounds.yMin, bounds.yMax - rect.height);
            rect.x = Mathf.Clamp(rect.x, bounds.xMin, maxX);
            rect.y = Mathf.Clamp(rect.y, bounds.yMin, maxY);
            return rect;
        }

        private static Vector2 placeAtClamped(Vector2 position, Rect safeBounds, float scale)
        {
            float halfWidth = PinWidth * scale * 0.5f;
            float height = PinHeight * scale;
            return new Vector2(
                Mathf.Clamp(position.x, safeBounds.xMin + halfWidth, safeBounds.xMax - halfWidth),
                Mathf.Clamp(position.y, safeBounds.yMin + height, safeBounds.yMax));
        }

        private static Rect pinBounds(Vector2 position, float scale)
        {
            float width = PinWidth * scale;
            float height = PinHeight * scale;
            return new Rect(
                position.x - width * 0.5f,
                position.y - height * 0.96f,
                width,
                height);
        }

        private static Rect getSafeBounds()
        {
            float left = Mathf.Min(SafeLeft, Screen.width * 0.25f);
            float right = Mathf.Max(left + 1f, Screen.width - SafeRight);
            float top = Mathf.Min(SafeTop, Screen.height * 0.25f);
            float bottom = Mathf.Max(top + 1f, Screen.height - SafeBottom);
            return Rect.MinMaxRect(left, top, right, bottom);
        }

        private static Vector2 viewportToScreen(Vector3 viewportPoint)
        {
            return new Vector2(
                Mathf.Round(viewportPoint.x * Screen.width),
                Mathf.Round((1f - viewportPoint.y) * Screen.height));
        }

        private static Vector2 getDirection(
            Camera camera,
            Vector3 worldPosition,
            Vector3 viewportPoint,
            Vector2 screenPoint,
            Vector2 screenCenter)
        {
            Vector2 direction;
            if (viewportPoint.z <= 0f)
            {
                Vector3 cameraLocal = camera.transform.InverseTransformPoint(worldPosition);
                direction = new Vector2(cameraLocal.x, -cameraLocal.y);
            }
            else
            {
                direction = screenPoint - screenCenter;
            }

            if (!isFinite(direction.x) || !isFinite(direction.y) || direction.sqrMagnitude < 0.0001f)
                direction = Vector2.up;
            return direction.normalized;
        }

        private static Vector2 getEdgePoint(
            Vector2 center,
            Vector2 direction,
            Rect safeBounds,
            out EdgeSide edge)
        {
            float xDistance = direction.x > 0f
                ? safeBounds.xMax - center.x
                : safeBounds.xMin - center.x;
            float yDistance = direction.y > 0f
                ? safeBounds.yMax - center.y
                : safeBounds.yMin - center.y;
            float xTime = Mathf.Abs(direction.x) > 0.0001f
                ? xDistance / direction.x
                : float.PositiveInfinity;
            float yTime = Mathf.Abs(direction.y) > 0.0001f
                ? yDistance / direction.y
                : float.PositiveInfinity;

            Vector2 point;
            if (xTime < yTime)
            {
                edge = direction.x > 0f ? EdgeSide.Right : EdgeSide.Left;
                point = center + direction * xTime;
            }
            else
            {
                edge = direction.y > 0f ? EdgeSide.Bottom : EdgeSide.Top;
                point = center + direction * yTime;
            }

            return placeAtClamped(point, safeBounds, 1f);
        }

        private static int compareProjections(Projection left, Projection right)
        {
            return left.Distance.CompareTo(right.Distance);
        }

        private Color colorFor(MarkerTarget target)
        {
            if (MarkerPalette.IsExtraction(target))
                return extractionColor;
            if (target.Quest)
                return taskColor;
            return whiteColor;
        }

        private static Color withAlpha(Color color, float alpha)
        {
            color.a *= alpha;
            return color;
        }

        private static bool isFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static Texture2D createPinTexture()
        {
            const int width = 40;
            const int height = 48;
            const int samplesPerAxis = 4;
            var pixels = new Color32[width * height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int coverage = 0;
                    for (int sy = 0; sy < samplesPerAxis; sy++)
                    {
                        for (int sx = 0; sx < samplesPerAxis; sx++)
                        {
                            float px = x + (sx + 0.5f) / samplesPerAxis;
                            float py = y + (sy + 0.5f) / samplesPerAxis;
                            float dx = px - 20f;
                            float dy = py - 33f;
                            bool outerCircle = dx * dx + dy * dy <= 17f * 17f;
                            bool point = py >= 1f
                                && py <= 24f
                                && Mathf.Abs(dx) <= (py - 1f) * 17f / 23f;
                            bool centerHole = dx * dx + dy * dy < 7f * 7f;
                            if ((outerCircle || point) && !centerHole)
                                coverage++;
                        }
                    }

                    byte alpha = (byte)(coverage * 255 / (samplesPerAxis * samplesPerAxis));
                    pixels[y * width + x] = new Color32(255, 255, 255, alpha);
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static string displayText(int distance, string label, bool displayName)
        {
            string range = "[" + distance + " m]";
            return displayName && !string.IsNullOrEmpty(label)
                ? label + " " + range
                : range;
        }

        private enum EdgeSide
        {
            Left,
            Right,
            Bottom,
            Top,
        }

        private struct Projection
        {
            public readonly MarkerVisual Visual;
            public readonly Vector2 ScreenPoint;
            public Vector2 DrawPoint;
            public readonly Vector2 Direction;
            public readonly bool OnScreen;
            public readonly float Distance;

            public Projection(
                MarkerVisual visual,
                Vector2 screenPoint,
                Vector2 drawPoint,
                Vector2 direction,
                bool onScreen,
                float distance)
            {
                Visual = visual;
                ScreenPoint = screenPoint;
                DrawPoint = drawPoint;
                Direction = direction;
                OnScreen = onScreen;
                Distance = distance;
            }
        }

        private sealed class MarkerVisual
        {
            public MarkerTarget Target;
            public string DistanceText;
            public Vector2 DistanceSize;
            public bool NamesShown;

            public MarkerVisual(MarkerTarget target)
            {
                Target = target;
                DistanceText = displayText(0, target.Label, false);
            }
        }
    }
}

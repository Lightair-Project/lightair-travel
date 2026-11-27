using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace LightairTravel
{
    /// <summary>The cockpit display's shared canvas, colours and building blocks.</summary>
    public static class HudKit
    {
        public static readonly Color Cyan = new Color(0.4f, 0.95f, 1f);
        public static readonly Color Dim = new Color(0.4f, 0.95f, 1f, 0.35f);
        public static readonly Color Magenta = new Color(1f, 0.4f, 0.75f);
        public static readonly Color Gold = new Color(1f, 0.78f, 0.35f);
        public static readonly Color Red = new Color(1f, 0.3f, 0.25f);
        public static readonly Color Panel = new Color(0.02f, 0.04f, 0.09f, 0.62f);
        public static readonly Color Off = new Color(0.03f, 0.05f, 0.1f);

        static RectTransform canvas;
        static Font font;
        static Sprite ring;

        public static RectTransform Canvas
        {
            get
            {
                if (canvas != null) return canvas;
                var go = new GameObject("HUD");
                var c = go.AddComponent<Canvas>();
                c.renderMode = RenderMode.ScreenSpaceOverlay;
                c.sortingOrder = 1000;
                var scaler = go.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 1f;
                canvas = go.GetComponent<RectTransform>();
                return canvas;
            }
        }

        public static Font Font => font != null ? font : font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        /// <summary>A rectangle anchored to a fraction of its parent (or the screen).</summary>
        public static Image Rect(string name, Vector2 min, Vector2 max, Color color, Transform parent = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent != null ? parent : Canvas, false);
            var image = go.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = min;
            rt.anchorMax = max;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return image;
        }

        /// <summary>A rectangle of fixed pixel size (at 1080p) placed at an anchor point.</summary>
        public static Image Box(string name, Vector2 anchor, Vector2 position, Vector2 size, Color color, Transform parent = null)
        {
            var image = Rect(name, anchor, anchor, color, parent);
            var rt = image.rectTransform;
            rt.sizeDelta = size;
            rt.anchoredPosition = position;
            return image;
        }

        public static Text Label(string name, Transform parent, TextAnchor align, int size, Color color, FontStyle style = FontStyle.Bold)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<Text>();
            text.font = Font;
            text.fontSize = size;
            text.fontStyle = style;
            text.alignment = align;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(12f, 0f);
            rt.offsetMax = new Vector2(-12f, 0f);
            return text;
        }

        /// <summary>Thin corner ticks around a panel, the HUD's frame motif.</summary>
        public static void Corners(Transform parent, Color color, float length = 14f, float thickness = 2f)
        {
            foreach (var (ax, ay) in new[] { (0f, 0f), (1f, 0f), (0f, 1f), (1f, 1f) })
            {
                float sx = ax == 0f ? 1f : -1f, sy = ay == 0f ? 1f : -1f;
                var a = new Vector2(ax, ay);
                Box("Tick", a, new Vector2(sx * length * 0.5f, sy * thickness * 0.5f), new Vector2(length, thickness), color, parent);
                Box("Tick", a, new Vector2(sx * thickness * 0.5f, sy * length * 0.5f), new Vector2(thickness, length), color, parent);
            }
        }

        public static Sprite Ring
        {
            get
            {
                if (ring != null) return ring;
                const int n = 128;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                    float a = Mathf.Clamp01(1f - Mathf.Abs(d - 0.9f) / 0.035f);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
                tex.Apply();
                ring = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
                return ring;
            }
        }
    }

    /// <summary>What the cockpit display shows this frame.</summary>
    public struct HudState
    {
        public Pose ship;
        public float speed;
        public float altitude;          // above the ground; < 0 when not over a planet
        public float shield;            // 0..1+ flash
        public int legIndex;
        public LegKind kind;
        public string place;            // the place's name
        public float legTime;           // seconds into the leg's own part (or into the jump)
        public float jump;              // seconds into the jump, < 0 when not jumping
        public string weapon;           // the weapon in use, or null
        public List<Vector3> targets;   // enemies in play
    }

    /// <summary>
    /// The cockpit display, on theme with the ship: a reticle ahead of the nose, speed and
    /// altitude, shield and weapon, a banner naming each new place, the jump drive's status,
    /// and brackets on the enemies. Drawn over everything, after post-processing.
    /// </summary>
    public sealed class Hud
    {
        readonly Camera cam;
        readonly RectTransform reticle;
        readonly Image reticleRing;
        readonly Text speed, altitude, sector, weapon, shieldText;
        readonly Image[] shieldBars = new Image[10];
        readonly CanvasGroup banner;
        readonly Text bannerTitle, bannerSub;
        readonly CanvasGroup jumpPanel;
        readonly Text jumpText;
        readonly Image jumpBar;
        readonly List<RectTransform> brackets = new List<RectTransform>();
        float shieldLevel = 1f;
        int bannerLeg = -1;
        float bannerStart;

        public Hud(Camera cam)
        {
            this.cam = cam;
            var canvas = HudKit.Canvas;

            // Reticle: a ring with four ticks and a dot, placed where the nose points.
            var r = HudKit.Box("Reticle", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(64f, 64f), Color.clear);
            reticle = r.rectTransform;
            reticleRing = HudKit.Rect("Ring", Vector2.zero, Vector2.one, HudKit.Cyan, reticle);
            reticleRing.sprite = HudKit.Ring;
            foreach (var (pos, size) in new[]
            {
                (new Vector2(0f, 42f), new Vector2(2f, 14f)), (new Vector2(0f, -42f), new Vector2(2f, 14f)),
                (new Vector2(42f, 0f), new Vector2(14f, 2f)), (new Vector2(-42f, 0f), new Vector2(14f, 2f)),
            })
                HudKit.Box("Tick", new Vector2(0.5f, 0.5f), pos, size, HudKit.Cyan, reticle);
            HudKit.Box("Dot", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(4f, 4f), HudKit.Cyan, reticle);

            // Flight panel, bottom left.
            var flight = HudKit.Box("Flight panel", new Vector2(0f, 0f), new Vector2(190f, 92f), new Vector2(340f, 116f), HudKit.Panel);
            HudKit.Corners(flight.transform, HudKit.Cyan);
            sector = Line(flight.transform, 0.68f, 1f, 20, HudKit.Gold);
            speed = Line(flight.transform, 0.36f, 0.68f, 26, HudKit.Cyan);
            altitude = Line(flight.transform, 0.04f, 0.36f, 20, HudKit.Dim);

            // Systems panel, bottom right.
            var systems = HudKit.Box("Systems panel", new Vector2(1f, 0f), new Vector2(-190f, 92f), new Vector2(340f, 116f), HudKit.Panel);
            HudKit.Corners(systems.transform, HudKit.Cyan);
            shieldText = Line(systems.transform, 0.68f, 1f, 20, HudKit.Cyan);
            shieldText.text = "SHIELD";
            for (int i = 0; i < shieldBars.Length; i++)
                shieldBars[i] = HudKit.Rect($"Shield {i}", new Vector2(0.05f + i * 0.09f, 0.42f), new Vector2(0.05f + i * 0.09f + 0.07f, 0.62f), HudKit.Cyan, systems.transform);
            weapon = Line(systems.transform, 0.04f, 0.38f, 20, HudKit.Magenta);

            // Banner for each new place.
            var b = HudKit.Box("Banner", new Vector2(0.5f, 0.72f), Vector2.zero, new Vector2(900f, 130f), Color.clear);
            banner = b.gameObject.AddComponent<CanvasGroup>();
            HudKit.Rect("Line", new Vector2(0.05f, 0.5f), new Vector2(0.95f, 0.505f), HudKit.Dim, b.transform);
            var top = HudKit.Rect("Title", new Vector2(0f, 0.5f), new Vector2(1f, 1f), Color.clear, b.transform);
            bannerTitle = HudKit.Label("Text", top.transform, TextAnchor.LowerCenter, 52, HudKit.Cyan);
            var bottom = HudKit.Rect("Sub", new Vector2(0f, 0f), new Vector2(1f, 0.48f), Color.clear, b.transform);
            bannerSub = HudKit.Label("Text", bottom.transform, TextAnchor.UpperCenter, 24, HudKit.Gold);
            banner.alpha = 0f;

            // Jump drive.
            var j = HudKit.Box("Jump", new Vector2(0.5f, 0.2f), Vector2.zero, new Vector2(560f, 70f), HudKit.Panel);
            jumpPanel = j.gameObject.AddComponent<CanvasGroup>();
            HudKit.Corners(j.transform, HudKit.Magenta);
            var jt = HudKit.Rect("Label", new Vector2(0f, 0.45f), new Vector2(1f, 1f), Color.clear, j.transform);
            jumpText = HudKit.Label("Text", jt.transform, TextAnchor.MiddleCenter, 24, HudKit.Magenta);
            HudKit.Rect("Bar back", new Vector2(0.06f, 0.16f), new Vector2(0.94f, 0.34f), HudKit.Off, j.transform);
            jumpBar = HudKit.Rect("Bar", new Vector2(0.06f, 0.16f), new Vector2(0.06f, 0.34f), HudKit.Magenta, j.transform);
            jumpPanel.alpha = 0f;
        }

        static Text Line(Transform parent, float y0, float y1, int size, Color color)
        {
            var row = HudKit.Rect("Row", new Vector2(0f, y0), new Vector2(1f, y1), Color.clear, parent);
            return HudKit.Label("Text", row.transform, TextAnchor.MiddleLeft, size, color);
        }

        public static string PlaceName(int seed, LegKind kind)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 900));
            string[] a = { "KE", "OR", "VA", "SY", "THA", "NE", "AU", "RI", "MO", "ZEL", "IX", "CA" };
            string[] b = { "SSA", "VIN", "RON", "LIS", "DRA", "MIR", "TEK", "NOVA", "LUX", "RHO", "VEN", "DOR" };
            string name = a[rng.NextInt(a.Length)] + b[rng.NextInt(b.Length)];
            string tail = kind switch
            {
                LegKind.Belt => $"{name}-{rng.NextInt(2, 12)} BELT",
                LegKind.Hole => $"{name} CRADLE",
                _ => $"{name} {(char)('A' + rng.NextInt(6))}",
            };
            return tail;
        }

        public void Apply(in HudState s)
        {
            // Reticle where the nose points, a long way ahead.
            var ahead = cam.WorldToViewportPoint(s.ship.position + s.ship.Forward * 400f);
            bool show = ahead.z > 0f && s.jump < 0f;
            reticle.gameObject.SetActive(show);
            if (show)
            {
                reticle.anchorMin = reticle.anchorMax = new Vector2(ahead.x, ahead.y);
                reticleRing.color = s.targets != null && s.targets.Count > 0 ? HudKit.Red : HudKit.Cyan;
            }

            sector.text = $"{s.legIndex + 1:00}  {s.place}";
            speed.text = $"SPD  {s.speed:0000} u/s";
            altitude.text = s.altitude >= 0f ? $"ALT  {s.altitude:0000} m" : "ALT  ----";

            // Shield: drops a little with each hit, recovers slowly.
            shieldLevel = Mathf.Clamp01(shieldLevel - s.shield * 0.02f + Time.unscaledDeltaTime * 0.04f);
            int lit = Mathf.CeilToInt(shieldLevel * shieldBars.Length);
            for (int i = 0; i < shieldBars.Length; i++)
                shieldBars[i].color = i < lit ? (s.shield > 0.3f ? Color.white : HudKit.Cyan) : HudKit.Off;
            weapon.text = s.weapon != null ? $"WPN  {s.weapon.ToUpperInvariant()}" : "WPN  SAFE";

            // Banner: a few seconds when a place begins.
            if (s.legIndex != bannerLeg && s.jump < 0f)
            {
                bannerLeg = s.legIndex;
                bannerStart = s.legTime;
                bannerTitle.text = $"SECTOR {s.legIndex + 1:00}";
                bannerSub.text = $"{s.place}  ·  {Kind(s.kind)}";
            }
            float bt = s.legTime - bannerStart;
            banner.alpha = s.jump < 0f ? Mathf.Clamp01(bt / 0.6f) * Mathf.Clamp01((4.5f - bt) / 1f) : 0f;

            // Jump drive.
            if (s.jump >= 0f)
            {
                jumpPanel.alpha = Mathf.Clamp01(s.jump / 0.3f) * Mathf.Clamp01((Warp.Length - s.jump) / 0.6f);
                float charge = Mathf.Clamp01(s.jump / Warp.JumpAt);
                if (s.jump < Warp.JumpAt)
                {
                    jumpText.text = charge < 0.98f ? "JUMP DRIVE  CHARGING" : "JUMP";
                    jumpBar.rectTransform.anchorMax = new Vector2(0.06f + 0.88f * charge, 0.34f);
                }
                else if (s.jump < Warp.ExitAt)
                {
                    bool blink = Mathf.Repeat(s.jump * 3f, 1f) < 0.6f;
                    jumpText.text = blink ? "LIGHT SPEED" : "";
                    float k = (s.jump - Warp.JumpAt) / (Warp.ExitAt - Warp.JumpAt);
                    jumpBar.rectTransform.anchorMax = new Vector2(0.06f + 0.88f * (1f - k), 0.34f);
                }
                else
                {
                    jumpText.text = "DROPPING OUT";
                    jumpBar.rectTransform.anchorMax = new Vector2(0.06f, 0.34f);
                }
            }
            else jumpPanel.alpha = 0f;

            // Brackets on the enemies.
            int used = 0;
            if (s.targets != null)
            {
                foreach (var target in s.targets)
                {
                    var v = cam.WorldToViewportPoint(target);
                    if (v.z <= 0f || v.x < -0.05f || v.x > 1.05f || v.y < -0.05f || v.y > 1.05f) continue;
                    if (used == brackets.Count) brackets.Add(Bracket());
                    var br = brackets[used++];
                    br.gameObject.SetActive(true);
                    br.anchorMin = br.anchorMax = new Vector2(v.x, v.y);
                    float size = Mathf.Clamp(4000f / Mathf.Max(v.z, 1f), 34f, 140f);
                    br.sizeDelta = new Vector2(size, size);
                }
            }
            for (int i = used; i < brackets.Count; i++) brackets[i].gameObject.SetActive(false);
        }

        static string Kind(LegKind kind) => kind switch
        {
            LegKind.Belt => "ASTEROID BELT",
            LegKind.Hole => "EVENT HORIZON",
            _ => "PLANETFALL",
        };

        RectTransform Bracket()
        {
            var b = HudKit.Box("Bracket", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(60f, 60f), Color.clear);
            HudKit.Corners(b.transform, HudKit.Red, 16f, 3f);
            return b.rectTransform;
        }
    }
}

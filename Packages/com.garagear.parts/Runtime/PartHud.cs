using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace GarageAR
{
    public enum AppMode { Scan, Mesh }

    /// <summary>Invisible surface behind the controls: taps that no control takes end up here.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class TapArea : Graphic, IPointerClickHandler
    {
        public event Action<Vector2> Tapped;
        protected override void OnPopulateMesh(VertexHelper vh) => vh.Clear();
        public void OnPointerClick(PointerEventData e)
        {
            if (!e.dragging) Tapped?.Invoke(new Vector2(e.position.x / Screen.width, e.position.y / Screen.height));
        }
    }

    /// <summary>Tappable element without Unity's Button transitions.</summary>
    public sealed class TapTarget : MonoBehaviour, IPointerClickHandler
    {
        public Action Tapped;
        public void OnPointerClick(PointerEventData e) => Tapped?.Invoke();
    }

    /// <summary>All 2D interface, built in code: reticle, name tag, bottom bar, mesh cards, messages.</summary>
    public sealed class PartHud : MonoBehaviour
    {
        static readonly Color Panel = new Color(0.05f, 0.07f, 0.09f, 0.90f), Cyan = new Color(0.10f, 0.82f, 1f, 1f),
            Soft = new Color(1f, 1f, 1f, 0.55f), Edge = new Color(1f, 1f, 1f, 0.12f);
        const float TabWidth = 230f, BarHeight = 124f, BarPadding = 10f, CardWidth = 290f, CardHeight = 270f;

        public event Action<AppMode> ModeChosen;
        public event Action<PartMesh> PartChosen;
        public event Action<Vector2> Tapped;

        public RectTransform Canvas { get; private set; }
        public RawImage Overlay { get; private set; }
        public RawImage Camera { get; private set; }

        readonly Graphic[][] _tabs = new Graphic[2][];
        readonly List<(PartMesh part, RoundedBox box)> _cards = new List<(PartMesh, RoundedBox)>();
        Text _meshLabel, _tagText, _stats, _toastText, _emptyText;
        RectTransform _bar, _slider, _tag, _leader, _strip, _toast, _content;
        CanvasGroup _tagGroup, _stripGroup, _toastGroup, _scanGroup;
        RoundedBox _tagBox;
        Image _reticle;
        AppMode _mode;
        float _toastUntil;
        Rect _safe;

        /// <param name="camera">Set when the frame must be drawn by us, behind the 3D meshes. Null in AR.</param>
        public static PartHud Create(Transform parent, Material overlay, Material frame, Camera camera)
        {
            var hud = new GameObject("HUD").AddComponent<PartHud>();
            hud.transform.SetParent(parent, false);
            hud.Build(overlay, frame, camera);
            return hud;
        }

        void Build(Material overlay, Material frame, Camera camera)
        {
            if (EventSystem.current == null)
                new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule))
                    .GetComponent<InputSystemUIInputModule>().AssignDefaultActions();

            if (camera != null)
            {
                var back = NewCanvas("Camera", RenderMode.ScreenSpaceCamera);
                back.worldCamera = camera;
                back.planeDistance = camera.farClipPlane * 0.9f;
                Camera = Add<RawImage>("Frame", back.transform);
                Stretch(Camera.rectTransform);
                Camera.material = frame;
                Camera.enabled = false;
            }

            var canvas = NewCanvas("Interface", RenderMode.ScreenSpaceOverlay);
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            Canvas = (RectTransform)canvas.transform;

            var taps = Add<TapArea>("Taps", Canvas);
            Stretch(taps.rectTransform);
            taps.raycastTarget = true;
            taps.Tapped += p => Tapped?.Invoke(p);

            var scan = Group("Scan", Canvas, out _scanGroup);
            Stretch(scan);
            Overlay = Add<RawImage>("Overlay", scan);
            Stretch(Overlay.rectTransform);
            Overlay.material = overlay;
            Overlay.enabled = false;
            _reticle = Add<Image>("Reticle", scan);
            _reticle.sprite = Ring(64, 5f);
            _reticle.rectTransform.sizeDelta = new Vector2(44f, 44f);

            var leader = Add<Image>("Leader", scan);
            leader.color = new Color(0.8f, 1f, 1f, 0.9f);
            _leader = leader.rectTransform;
            leader.gameObject.SetActive(false);
            _tagBox = Box("Tag", scan, 32f);
            _tag = _tagBox.rectTransform;
            _tagGroup = _tag.gameObject.AddComponent<CanvasGroup>();
            _tagGroup.alpha = 0f;
            _tagText = AddText("Name", _tag, 34, TextAnchor.MiddleCenter);
            Stretch(_tagText.rectTransform);

            _stats = AddText("Stats", Canvas, 24, TextAnchor.UpperCenter);
            _stats.color = Soft;
            Pin(_stats.rectTransform, new Vector2(0.5f, 1f), new Vector2(900f, 80f));

            BuildStrip();
            BuildToast();
            BuildBar();
            SetMode(AppMode.Scan, true);
        }

        void BuildBar()
        {
            var box = Box("Bar", Canvas, BarHeight * 0.5f);
            box.raycastTarget = true; // taps on the padding must not reach the car
            _bar = box.rectTransform;
            Pin(_bar, new Vector2(0.5f, 0f), new Vector2(TabWidth * 2f + BarPadding * 2f, BarHeight));

            var slider = Box("Selected", _bar, BarHeight * 0.5f - BarPadding);
            slider.color = new Color(1f, 1f, 1f, 0.13f);
            slider.BorderColor = new Color(1f, 1f, 1f, 0.10f);
            _slider = slider.rectTransform;
            _slider.sizeDelta = new Vector2(TabWidth, BarHeight - BarPadding * 2f);

            Tab(AppMode.Scan, "Scan", LineIcon.Scan);
            _meshLabel = Tab(AppMode.Mesh, "Mesh", LineIcon.Mesh);
        }

        Text Tab(AppMode mode, string label, Vector2[] icon)
        {
            var hit = Add<TapArea>(label, _bar);
            hit.raycastTarget = true;
            hit.rectTransform.sizeDelta = new Vector2(TabWidth, BarHeight);
            hit.rectTransform.anchoredPosition = new Vector2(TabX(mode), 0f);
            hit.Tapped += _ => ModeChosen?.Invoke(mode);
            var pic = Add<LineIcon>("Icon", hit.rectTransform);
            pic.Lines = icon;
            pic.rectTransform.sizeDelta = new Vector2(38f, 38f);
            pic.rectTransform.anchoredPosition = new Vector2(-62f, 0f);
            var text = AddText("Label", hit.rectTransform, 34, TextAnchor.MiddleLeft);
            text.rectTransform.sizeDelta = new Vector2(150f, 60f);
            text.rectTransform.anchoredPosition = new Vector2(47f, 0f);
            text.supportRichText = true;
            text.text = label;
            _tabs[(int)mode] = new Graphic[] { pic, text };
            return text;
        }

        static float TabX(AppMode mode) => mode == AppMode.Scan ? -TabWidth * 0.5f : TabWidth * 0.5f;

        void BuildStrip()
        {
            _strip = Group("Meshes", Canvas, out _stripGroup);
            _strip.anchorMin = Vector2.zero; _strip.anchorMax = new Vector2(1f, 0f); _strip.pivot = new Vector2(0.5f, 0f);
            _strip.sizeDelta = new Vector2(0f, CardHeight);
            _strip.gameObject.AddComponent<RectMask2D>();
            _content = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
            _content.SetParent(_strip, false);
            _content.anchorMin = Vector2.zero; _content.anchorMax = new Vector2(0f, 1f); _content.pivot = new Vector2(0f, 0.5f);
            var scroll = _strip.gameObject.AddComponent<ScrollRect>();
            scroll.content = _content; scroll.viewport = _strip;
            scroll.vertical = false; scroll.horizontal = true;

            _emptyText = AddText("Empty", _strip, 30, TextAnchor.MiddleCenter);
            _emptyText.text = "Nessuna mesh ancora.\nIn Scan tocca un pezzo evidenziato.";
            _emptyText.color = Soft;
            Stretch(_emptyText.rectTransform);
        }

        void BuildToast()
        {
            var box = Box("Message", Canvas, 36f);
            _toast = box.rectTransform;
            _toastGroup = _toast.gameObject.AddComponent<CanvasGroup>();
            _toastGroup.alpha = 0f; _toastGroup.blocksRaycasts = false;
            Pin(_toast, new Vector2(0.5f, 0f), new Vector2(400f, 72f));
            _toastText = AddText("Text", _toast, 28, TextAnchor.MiddleCenter);
            Stretch(_toastText.rectTransform);
        }

        public void SetMode(AppMode mode, bool now = false)
        {
            _mode = mode;
            if (now) _slider.anchoredPosition = new Vector2(TabX(mode), 0f);
            for (int i = 0; i < 2; i++)
                foreach (var g in _tabs[i]) g.color = i == (int)mode ? Color.white : Soft;
            _scanGroup.alpha = mode == AppMode.Scan ? 1f : 0f;
            _stripGroup.alpha = mode == AppMode.Mesh ? 1f : 0f;
            _stripGroup.blocksRaycasts = _stripGroup.interactable = mode == AppMode.Mesh;
        }

        public void ShowParts(IReadOnlyList<PartMesh> parts, PartMesh selected)
        {
            foreach (var c in _cards) Destroy(c.box.gameObject);
            _cards.Clear();
            const float gap = 20f, margin = 32f;
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                var box = Box(part.Name, _content, 40f);
                box.raycastTarget = true;
                box.gameObject.AddComponent<TapTarget>().Tapped = () => PartChosen?.Invoke(part);
                var r = box.rectTransform;
                r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 0.5f);
                r.sizeDelta = new Vector2(CardWidth, CardHeight - 8f);
                r.anchoredPosition = new Vector2(margin + i * (CardWidth + gap), 0f);
                var thumb = Add<MeshThumb>("Preview", r);
                thumb.rectTransform.sizeDelta = new Vector2(CardWidth - 72f, 124f);
                thumb.rectTransform.anchoredPosition = new Vector2(0f, 36f);
                thumb.Show(part);
                var name = AddText("Name", r, 27, TextAnchor.MiddleCenter);
                name.text = part.Name;
                name.rectTransform.sizeDelta = new Vector2(CardWidth - 20f, 36f);
                name.rectTransform.anchoredPosition = new Vector2(0f, -60f);
                var size = AddText("Size", r, 23, TextAnchor.MiddleCenter);
                Vector3 s = part.LocalBounds.size;
                // "~" marks sizes that come from a guess and not from tracked points.
                size.text = $"{(part.Depth == DepthSource.TypicalSize ? "~" : "")}{s.x * 100f:0} x {s.y * 100f:0} cm";
                size.color = Soft;
                size.rectTransform.sizeDelta = new Vector2(CardWidth - 20f, 32f);
                size.rectTransform.anchoredPosition = new Vector2(0f, -97f);
                _cards.Add((part, box));
            }
            _content.sizeDelta = new Vector2(margin * 2f + parts.Count * (CardWidth + gap) - gap, 0f);
            _emptyText.enabled = parts.Count == 0;
            _meshLabel.text = parts.Count == 0 ? "Mesh" : $"Mesh <color=#1AD1FF>{parts.Count}</color>";
            Select(selected);
        }

        public void Select(PartMesh part)
        {
            foreach (var c in _cards) c.box.BorderColor = part != null && c.part == part ? Cyan : Edge;
        }

        public void Say(string text, float seconds = 2.2f)
        {
            _toastText.text = text;
            _toast.sizeDelta = new Vector2(Mathf.Min(_toastText.preferredWidth + 64f, Canvas.rect.width - 48f), 72f);
            _toastUntil = Time.unscaledTime + seconds;
        }

        public void Status(string text) => _stats.text = text ?? "";

        /// <param name="anchor">Centre of the part, canvas coordinates.</param>
        /// <param name="top">Height of its upper edge.</param>
        public void Tag(string text, bool visible, bool working, Vector2 anchor, float top)
        {
            _tagGroup.alpha = Mathf.MoveTowards(_tagGroup.alpha, visible ? 1f : 0f, Time.deltaTime * 6f);
            _reticle.color = working ? Cyan : new Color(1f, 1f, 1f, 0.9f);
            _tagBox.BorderColor = working ? Cyan : Edge;
            if (!visible) { _leader.gameObject.SetActive(false); return; }
            _tagText.text = text;
            Vector2 size = Canvas.rect.size;
            float halfW = _tagText.preferredWidth * 0.5f + 32f;
            _tag.sizeDelta = new Vector2(halfW * 2f, 64f);
            var at = new Vector2(Mathf.Clamp(anchor.x, halfW + 24f - size.x * 0.5f, size.x * 0.5f - halfW - 24f),
                                 Mathf.Clamp(top + 70f, -size.y * 0.5f + 320f, size.y * 0.5f - 240f));
            _tag.anchoredPosition = at;
            float gap = at.y - 32f - anchor.y;
            _leader.gameObject.SetActive(gap > 8f);
            _leader.anchoredPosition = new Vector2(Mathf.Clamp(anchor.x, at.x - halfW + 12f, at.x + halfW - 12f), anchor.y + gap * 0.5f);
            _leader.sizeDelta = new Vector2(3f, Mathf.Max(0f, gap));
        }

        void Update()
        {
            float k = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
            _slider.anchoredPosition = Vector2.Lerp(_slider.anchoredPosition, new Vector2(TabX(_mode), 0f), k);
            _toastGroup.alpha = Mathf.MoveTowards(_toastGroup.alpha, Time.unscaledTime < _toastUntil ? 1f : 0f, Time.unscaledDeltaTime * 6f);

            // Notch and home indicator, in canvas units.
            float unit = Canvas.rect.height / Screen.height;
            _safe = Screen.safeArea;
            float bottom = Mathf.Max(_safe.yMin * unit, 20f) + 12f, top = (Screen.height - _safe.yMax) * unit + 16f;
            _bar.anchoredPosition = new Vector2(0f, bottom);
            _strip.anchoredPosition = new Vector2(0f, bottom + BarHeight + 24f);
            float over = _mode == AppMode.Mesh ? CardHeight + 24f : 0f;
            _toast.anchoredPosition = new Vector2(0f, bottom + BarHeight + 24f + over);
            _stats.rectTransform.anchoredPosition = new Vector2(0f, -top);
        }

        Canvas NewCanvas(string name, RenderMode mode)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(transform, false);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = mode;
            canvas.additionalShaderChannels |= RoundedBox.Channels;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            return canvas;
        }

        static RoundedBox Box(string name, Transform parent, float radius)
        {
            var b = Add<RoundedBox>(name, parent);
            b.color = Panel;
            b.Radius = radius;
            b.BorderColor = Edge;
            return b;
        }

        static RectTransform Group(string name, Transform parent, out CanvasGroup group)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasGroup));
            go.transform.SetParent(parent, false);
            group = go.GetComponent<CanvasGroup>();
            return (RectTransform)go.transform;
        }

        static T Add<T>(string name, Transform parent) where T : Graphic
        {
            var g = new GameObject(name, typeof(RectTransform)).AddComponent<T>();
            g.transform.SetParent(parent, false);
            g.raycastTarget = false;
            return g;
        }

        static Text AddText(string name, Transform parent, int size, TextAnchor align)
        {
            var t = Add<Text>(name, parent);
            t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.fontSize = size; t.alignment = align; t.color = Color.white;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        static void Pin(RectTransform r, Vector2 anchor, Vector2 size)
        {
            r.anchorMin = r.anchorMax = r.pivot = anchor;
            r.sizeDelta = size;
        }

        static void Stretch(RectTransform r)
        {
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = r.offsetMax = Vector2.zero;
        }

        static Sprite Ring(int size, float width)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            float c = (size - 1) * 0.5f, r = c - width * 0.5f - 1f;
            for (int i = 0; i < px.Length; i++)
            {
                float d = Mathf.Sqrt((i % size - c) * (i % size - c) + (i / size - c) * (i / size - c));
                float a = Mathf.Max(Mathf.Clamp01(width * 0.5f + 0.5f - Mathf.Abs(d - r)), Mathf.Clamp01(3.5f - d));
                px[i] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
            t.SetPixels32(px); t.Apply();
            return Sprite.Create(t, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }
    }
}

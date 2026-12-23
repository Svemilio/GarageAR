using System;
using System.Collections;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace GarageAR
{
    /// <summary>
    /// Live prototype: camera -> part segmentation on device -> mesh overlay on the part under the reticle.
    /// Tap a part to pin it, tap again to release it.
    /// </summary>
    public sealed class PartHighlighter : MonoBehaviour
    {
        [Header("Assets")]
        public ModelAsset model;
        public Shader overlayShader;
        public Shader uprightShader;

        [Header("Camera")]
        [Tooltip("Optional: use this image instead of the camera, handy in the editor.")]
        public Texture2D testImage;
        public Vector2Int requestedSize = new Vector2Int(1280, 720);
        public int requestedFps = 60;
        [Tooltip("Show the frame the mask was computed on. The overlay never slides off the part, at the cost of a small delay.")]
        public bool syncOverlayToFrame = true;

        [Header("Look")]
        [Range(0f, 1f)] public float otherParts = 1f;
        [Range(2f, 14f)] public float meshDensity = 8f;
        public bool showStats = true;

        // Network input, both multiples of 32. Output is a quarter of this.
        const int LongSide = 416, ShortSide = 256;

        WebCamTexture _cam;
        RenderTexture _live, _pending, _ready, _input;
        Worker _worker;
        Tensor<float> _tensor;
        PartAnalyzer _parts;
        Texture2D[] _prob;
        Texture2D _focus;
        Material _overlay, _upright;
        RawImage _screen;
        RectTransform _canvas, _tag, _leader;
        CanvasGroup _tagGroup;
        Text _tagText, _stats;
        Image _reticle;
        bool _busy, _hasMask, _stopped;
        float _lastMaskTime, _inferenceMs, _maskFps, _focusStrength;
        string _error, _hint;

        static readonly int P0 = Shader.PropertyToID("_P0"), P1 = Shader.PropertyToID("_P1"), P2 = Shader.PropertyToID("_P2"),
            FocusTex = Shader.PropertyToID("_Focus"), FocusFrame = Shader.PropertyToID("_FocusFrame"),
            FocusInfo = Shader.PropertyToID("_FocusInfo"), View = Shader.PropertyToID("_View"),
            UvX = Shader.PropertyToID("_UvX"), UvY = Shader.PropertyToID("_UvY"), ToGamma = Shader.PropertyToID("_ToGamma");

        IEnumerator Start()
        {
            Application.targetFrameRate = 60;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            _overlay = new Material(overlayShader);
            _upright = new Material(uprightShader);
            BuildUi();
            _worker = new Worker(ModelLoader.Load(model),
                SystemInfo.supportsComputeShaders ? BackendType.GPUCompute : BackendType.CPU);

            if (testImage != null) yield break;
            yield return AskPermission();
#if UNITY_EDITOR
            Debug.Log($"Garage AR: permesso fotocamera {(HasPermission() ? "concesso" : "negato")}");
#endif
            if (!HasPermission()) { _error = "Consenti l'uso della fotocamera nelle Impostazioni"; yield break; }
            OpenCamera();
#if UNITY_EDITOR
            yield return FollowUnityRemote();
#endif
        }

        static IEnumerator AskPermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (HasPermission()) yield break;
            bool done = false;
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => done = true;
            callbacks.PermissionDenied += _ => done = true;
            UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera, callbacks);
            while (!done) yield return null;
#else
            yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
#endif
        }

        static bool HasPermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera);
#else
            return Application.HasUserAuthorization(UserAuthorization.WebCam);
#endif
        }

        void OpenCamera()
        {
            var devices = WebCamTexture.devices;
            if (devices.Length == 0) { _error = "Nessuna fotocamera trovata"; return; }
            var pick = devices[0];
            foreach (var d in devices)
                if (!d.isFrontFacing) { pick = d; break; }
            foreach (var d in devices)
                if (!d.isFrontFacing && d.kind == WebCamKind.WideAngle) { pick = d; break; }
            Play(pick.name);
        }

        void Play(string device)
        {
            if (_cam != null) { _cam.Stop(); Destroy(_cam); }
            _error = null;
            _cam = new WebCamTexture(device, requestedSize.x, requestedSize.y, requestedFps);
            _cam.Play();
        }

#if UNITY_EDITOR
        /// <summary>
        /// Editor only: starts on the computer webcam and moves to the phone as soon as Unity Remote
        /// exposes its cameras, going back to the webcam if the phone disconnects.
        /// </summary>
        IEnumerator FollowUnityRemote()
        {
            string known = null;
            var wait = new WaitForSecondsRealtime(0.5f);
            while (true)
            {
                var devices = WebCamTexture.devices;
                string names = devices.Length == 0 ? "nessuna" :
                    string.Join(", ", Array.ConvertAll(devices, d => $"{d.name} ({(d.isFrontFacing ? "frontale" : "posteriore")})"));
                if (names != known) { known = names; Debug.Log($"Garage AR: fotocamere: {names}"); }

                string phone = null;
                foreach (var d in devices)
                    if (d.name.Contains("Remote")) { phone = d.name; if (!d.isFrontFacing) break; }

                string current = _cam != null ? _cam.deviceName : null;
                if (phone != null && phone != current)
                {
                    Debug.Log($"Garage AR: passo a {phone}");
                    Play(phone);
                }
                else if (phone == null && !Array.Exists(devices, d => d.name == current)) OpenCamera();

                bool connected = UnityEditor.EditorApplication.isRemoteConnected;
                _hint = phone != null ? "Fotocamera del telefono"
                    : connected ? "Unity Remote collegato, aspetto la sua fotocamera"
                    : "Webcam del computer, aspetto Unity Remote";
                yield return wait;
            }
        }
#endif

        void Update()
        {
            HandleTap();
            Texture source = testImage != null ? testImage : _cam;
            // WebCamTexture reports a tiny placeholder size until the first real frame.
            bool haveFrame = testImage != null || (_cam != null && _cam.width > 32 && _cam.didUpdateThisFrame);
            if (haveFrame)
            {
                Straighten(source);
                if (!_busy) Detect();
            }
            Draw();
        }

        void Straighten(Texture source)
        {
            int angle = testImage != null ? 0 : ((_cam.videoRotationAngle % 360) + 360) % 360;
            bool flip = testImage == null && _cam.videoVerticallyMirrored;
            bool swap = angle == 90 || angle == 270;
            int w = swap ? source.height : source.width, h = swap ? source.width : source.height;
            // Buffers are replaced only between two inferences, because one of them is in use during it.
            if (_live == null || ((_live.width != w || _live.height != h) && !_busy)) Allocate(w, h);

            // Screen = Rotate(-angle) * Flip * camera, so camera = Flip * Rotate(angle) * screen.
            float c = Mathf.Round(Mathf.Cos(angle * Mathf.Deg2Rad)), s = Mathf.Round(Mathf.Sin(angle * Mathf.Deg2Rad));
            float sign = flip ? -1f : 1f;
            _upright.SetVector(UvX, new Vector4(c, -s, 0.5f - 0.5f * (c - s), 0f));
            _upright.SetVector(UvY, new Vector4(sign * s, sign * c, 0.5f - 0.5f * sign * (s + c), 0f));
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear && GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            _upright.SetFloat(ToGamma, linear ? 1f : 0f);
            Graphics.Blit(source, _live, _upright);
        }

        void Allocate(int w, int h)
        {
            ReleaseBuffers();
            _live = NewFrame(w, h); _pending = NewFrame(w, h); _ready = NewFrame(w, h);
            int iw = w >= h ? LongSide : ShortSide, ih = w >= h ? ShortSide : LongSide;
            _input = new RenderTexture(iw, ih, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            _tensor = new Tensor<float>(new TensorShape(1, 3, ih, iw));
            _parts = new PartAnalyzer(iw / 4, ih / 4);
            _prob = new Texture2D[3];
            for (int i = 0; i < 3; i++) _prob[i] = NewMask(TextureFormat.RGBA32);
            _focus = NewMask(TextureFormat.R8);
            _overlay.SetTexture(P0, _prob[0]); _overlay.SetTexture(P1, _prob[1]); _overlay.SetTexture(P2, _prob[2]);
            _overlay.SetTexture(FocusTex, _focus);
            _hasMask = false;
        }

        // Frames hold gamma values in a linear texture, so the network and the effect see them unchanged.
        static RenderTexture NewFrame(int w, int h)
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            { useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            rt.Create();
            return rt;
        }

        Texture2D NewMask(TextureFormat format)
        {
            var t = new Texture2D(_parts.Width, _parts.Height, format, false, true)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            t.SetPixelData(new byte[_parts.Width * _parts.Height * (format == TextureFormat.R8 ? 1 : 4)], 0);
            t.Apply(false);
            return t;
        }

        async void Detect()
        {
            _busy = true;
            try
            {
                (_live, _pending) = (_pending, _live);
                float started = Time.realtimeSinceStartup;
                Graphics.Blit(_pending, _input);
                TextureConverter.ToTensor(_input, _tensor, new TextureTransform().SetCoordOrigin(CoordOrigin.TopLeft));
                _worker.Schedule(_tensor);
                var output = (Tensor<float>)_worker.PeekOutput();
                using (var cpu = await output.ReadbackAndCloneAsync())
                {
                    if (_stopped) return;
                    float now = Time.realtimeSinceStartup, dt = Mathf.Clamp(now - _lastMaskTime, 0.005f, 0.25f);
                    _lastMaskTime = now;
                    _inferenceMs = Mathf.Lerp(_inferenceMs, (now - started) * 1000f, 0.1f);
                    _maskFps = Mathf.Lerp(_maskFps, 1f / dt, 0.1f);
                    _parts.Process(cpu.AsReadOnlySpan(), 0.5f, 0.5f, (float)_pending.width / _pending.height, dt);
                }
                for (int i = 0; i < 3; i++) { _prob[i].SetPixelData(_parts.Probabilities[i], 0); _prob[i].Apply(false); }
                _focus.SetPixelData(_parts.FocusMask, 0); _focus.Apply(false);
                (_ready, _pending) = (_pending, _ready);
                _hasMask = true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _error = "Errore nel riconoscimento, vedi la console";
                enabled = false;
            }
            finally
            {
                _busy = false;
                if (_stopped) ReleaseAll();
            }
        }

        void Draw()
        {
            string speed = showStats && _hasMask ? $"{_maskFps:0} fps   {_inferenceMs:0} ms" : null;
            _stats.text = _error ?? (_hint != null && speed != null ? _hint + "\n" + speed : _hint ?? speed ?? "");
            if (_live == null) return;
            var frame = syncOverlayToFrame && _hasMask ? _ready : _live;
            _screen.texture = frame;
            _screen.enabled = true;
            _screen.uvRect = CoverRect((float)frame.width / frame.height, _canvas.rect.width / _canvas.rect.height);

            bool focused = _hasMask && _parts.FocusClass != 0;
            _focusStrength = Mathf.MoveTowards(_focusStrength, focused ? 1f : 0f, Time.deltaTime * 5f);
            _overlay.SetVector(View, new Vector4((float)frame.width / frame.height, Time.time, otherParts, meshDensity));
            if (_hasMask)
            {
                _overlay.SetVector(FocusFrame, new Vector4(_parts.CenterX, 1f - _parts.CenterY, _parts.AxisX, -_parts.AxisY));
                _overlay.SetVector(FocusInfo, new Vector4(_parts.FocusClass, _parts.FocusAge, _parts.Extent, _focusStrength));
            }
            DrawTag(focused);
        }

        void DrawTag(bool focused)
        {
            _tagGroup.alpha = Mathf.MoveTowards(_tagGroup.alpha, focused ? 1f : 0f, Time.deltaTime * 6f);
            bool pinned = focused && _parts.Pinned;
            _reticle.color = pinned ? new Color(0.1f, 0.82f, 1f, 1f) : new Color(1f, 1f, 1f, 0.9f);
            if (!focused) return;
            _tagText.text = PartAnalyzer.Names[_parts.FocusClass];
            Vector2 size = _canvas.rect.size;
            Vector2 anchor = ToCanvas(_parts.CenterX, _parts.CenterY);
            float y = ToCanvas(_parts.CenterX, _parts.Top).y + 70f;
            float halfW = _tagText.preferredWidth * 0.5f + 28f;
            _tag.sizeDelta = new Vector2(halfW * 2f, 64f);
            var at = new Vector2(Mathf.Clamp(anchor.x, halfW + 24f - size.x * 0.5f, size.x * 0.5f - halfW - 24f),
                                 Mathf.Clamp(y, -size.y * 0.5f + 120f, size.y * 0.5f - 160f));
            _tag.anchoredPosition = at;
            float gap = at.y - 32f - anchor.y;
            _leader.gameObject.SetActive(gap > 8f);
            _leader.anchoredPosition = new Vector2(Mathf.Clamp(anchor.x, at.x - halfW + 12f, at.x + halfW - 12f), anchor.y + gap * 0.5f);
            _leader.sizeDelta = new Vector2(3f, Mathf.Max(0f, gap));
        }

        void HandleTap()
        {
            var pointer = Pointer.current;
            if (pointer == null || !pointer.press.wasPressedThisFrame || !_hasMask) return;
            if (_parts.Pinned) _parts.Unpin(); else _parts.Pin();
        }

        // Frame coordinates (0..1, top-left origin) to canvas coordinates centred on the screen.
        Vector2 ToCanvas(float x, float y)
        {
            Rect uv = _screen.uvRect;
            return new Vector2(((x - uv.x) / uv.width - 0.5f) * _canvas.rect.width,
                               ((1f - y - uv.y) / uv.height - 0.5f) * _canvas.rect.height);
        }

        static Rect CoverRect(float frame, float screen)
        {
            if (frame > screen) { float w = screen / frame; return new Rect((1f - w) * 0.5f, 0f, w, 1f); }
            float h = frame / screen; return new Rect(0f, (1f - h) * 0.5f, 1f, h);
        }

        void BuildUi()
        {
            var go = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(transform, false);
            go.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            _canvas = (RectTransform)go.transform;

            _screen = Add<RawImage>("Camera", _canvas);
            Stretch(_screen.rectTransform);
            _screen.material = _overlay;
            _screen.enabled = false;

            _reticle = Add<Image>("Reticle", _canvas);
            _reticle.sprite = Ring(64, 5f);
            _reticle.rectTransform.sizeDelta = new Vector2(44f, 44f);

            var tag = Add<Image>("Tag", _canvas);
            tag.color = new Color(0.02f, 0.05f, 0.07f, 0.82f);
            _tag = tag.rectTransform;
            _tagGroup = tag.gameObject.AddComponent<CanvasGroup>();
            _tagGroup.alpha = 0f;
            var leader = Add<Image>("Leader", _canvas);
            leader.color = new Color(0.8f, 1f, 1f, 0.9f);
            _leader = leader.rectTransform;
            leader.gameObject.SetActive(false);

            _tagText = AddText("Name", _tag, 34, TextAnchor.MiddleCenter);
            Stretch(_tagText.rectTransform);
            _stats = AddText("Stats", _canvas, 24, TextAnchor.LowerCenter);
            Stretch(_stats.rectTransform);
            _stats.rectTransform.offsetMin = new Vector2(0f, 48f);
            _stats.color = new Color(1f, 1f, 1f, 0.75f);
        }

        static T Add<T>(string name, RectTransform parent) where T : Graphic
        {
            var g = new GameObject(name, typeof(RectTransform)).AddComponent<T>();
            g.transform.SetParent(parent, false);
            g.raycastTarget = false;
            return g;
        }

        static Text AddText(string name, RectTransform parent, int size, TextAnchor align)
        {
            var t = Add<Text>(name, parent);
            t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.fontSize = size; t.alignment = align; t.color = Color.white;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            return t;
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

        void OnApplicationPause(bool paused)
        {
            if (_cam == null) return;
            if (paused) _cam.Pause(); else _cam.Play();
        }

        void OnDestroy()
        {
            _stopped = true;
            if (_cam != null) { _cam.Stop(); Destroy(_cam); }
            if (!_busy) ReleaseAll(); // otherwise Detect releases when the readback ends
        }

        void ReleaseAll()
        {
            ReleaseBuffers();
            _worker?.Dispose(); _worker = null;
            if (_overlay != null) Destroy(_overlay);
            if (_upright != null) Destroy(_upright);
        }

        void ReleaseBuffers()
        {
            foreach (var rt in new[] { _live, _pending, _ready, _input })
                if (rt != null) { rt.Release(); Destroy(rt); }
            _live = _pending = _ready = _input = null;
            _tensor?.Dispose(); _tensor = null;
            if (_prob != null) foreach (var t in _prob) Destroy(t);
            if (_focus != null) Destroy(_focus);
            _prob = null; _focus = null;
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.XR.ARFoundation;

namespace GarageAR
{
    /// <summary>
    /// Live prototype: camera -> part segmentation on device -> highlight on the part under the reticle.
    /// A tap on the highlighted part stops the recognition, extracts its mesh once, then lets it go on.
    /// On iPhone the camera is ARKit's and meshes stay in world space. Elsewhere (editor, no ARKit) it is the
    /// webcam or a test image, with a still camera, to try the flow without a phone.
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

        // Long side of the network input. The short side follows the frame, both multiples of 32.
        // Output is a quarter of this.
        const int LongSide = 480, Multiple = 32;
        const int ArFrame = 960;           // long side of the copy of the ARKit frame
        const float MinLock = 0.45f;       // seconds: long enough to see what happened

        WebCamTexture _cam;
        RenderTexture _live, _pending, _ready, _input;
        Worker _worker;
        Tensor<float> _tensor;
        PartAnalyzer _parts;
        Texture2D[] _prob;
        Texture2D _focus;
        Material _overlay, _upright, _frame;
        PartHud _hud;
        ArRig _rig;                        // null without AR
        Camera _camera;
        CameraView _pendingView, _readyView;
        readonly PartExtractor _extractor = new PartExtractor();
        readonly List<PartMesh> _meshes = new List<PartMesh>();
        PartMesh _selected;
        AppMode _mode = AppMode.Scan;
        bool _busy, _hasMask, _stopped;
        bool _extracting;                  // the semaphore: while true nothing touches _parts
        float _lastMaskTime, _inferenceMs, _maskFps, _focusStrength;
        string _error, _hint;

        bool Recognising => _mode == AppMode.Scan && !_extracting;

        static readonly int P0 = Shader.PropertyToID("_P0"), P1 = Shader.PropertyToID("_P1"), P2 = Shader.PropertyToID("_P2"),
            FocusTex = Shader.PropertyToID("_Focus"), FocusFrame = Shader.PropertyToID("_FocusFrame"),
            FocusInfo = Shader.PropertyToID("_FocusInfo"), View = Shader.PropertyToID("_View"), ToCapture = Shader.PropertyToID("_ToCapture"),
            UvX = Shader.PropertyToID("_UvX"), UvY = Shader.PropertyToID("_UvY"), ToGamma = Shader.PropertyToID("_ToGamma");

        IEnumerator Start()
        {
            Application.targetFrameRate = 60;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            _overlay = new Material(overlayShader);
            _upright = new Material(uprightShader);
            _frame = new Material(Resources.Load<Shader>("GarageAR/CameraFrame"));
            _worker = new Worker(ModelLoader.Load(model),
                SystemInfo.supportsComputeShaders ? BackendType.GPUCompute : BackendType.CPU);

            _camera = Camera.main;
            _camera.cullingMask = ~0; // the scene used to be all 2D and drew nothing
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 100f;
            bool ar = false;
#if UNITY_IOS && !UNITY_EDITOR
            if (testImage == null)
            {
                yield return ARSession.CheckAvailability();
                ar = ARSession.state >= ARSessionState.Ready;
            }
#endif
            if (ar) _rig = ArRig.Create(_camera);
            _hud = PartHud.Create(transform, _overlay, _frame, ar ? null : _camera);
            _hud.Tapped += OnTap;
            _hud.ModeChosen += SetMode;
            _hud.PartChosen += Choose;
            if (ar) yield break;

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
            if (_hud == null) return;
            if (Recognising) Recognise();
            Draw();
        }

        void Recognise()
        {
            if (_rig != null)
            {
                if (!_rig.HasFrame || _busy) return;
                bool wide = Screen.width > Screen.height;
                int side = Mathf.RoundToInt(ArFrame * (wide ? (float)Screen.height / Screen.width : (float)Screen.width / Screen.height));
                Resize(wide ? ArFrame : side, wide ? side : ArFrame);
                _rig.CopyFrame(_live, _upright);
                Detect();
                return;
            }
            Texture source = testImage != null ? testImage : _cam;
            // WebCamTexture reports a tiny placeholder size until the first real frame.
            bool haveFrame = testImage != null || (_cam != null && _cam.width > 32 && _cam.didUpdateThisFrame);
            if (!haveFrame) return;
            Straighten(source);
            if (!_busy) Detect();
        }

        void SetMode(AppMode mode)
        {
            if (mode == _mode || _extracting) return;
            _mode = mode;
            _selected = null;
            _hud.SetMode(mode);
            _hud.Select(null);
            ShowMeshes();
        }

        void Choose(PartMesh part)
        {
            _selected = _selected == part ? null : part;
            _hud.Select(_selected);
            ShowMeshes();
        }

        // Meshes stay faintly visible while scanning, so it is clear what has already been captured.
        void ShowMeshes()
        {
            foreach (var m in _meshes)
            {
                m.Selected = m == _selected;
                m.TargetStrength = _mode == AppMode.Scan ? 0.35f : _selected == null || m == _selected ? 1f : 0.3f;
            }
        }

        /// <param name="screen">0..1, bottom-left origin.</param>
        void OnTap(Vector2 screen)
        {
            if (!Recognising || !_hasMask) return;
            Rect crop = _hud.Overlay.uvRect;
            var frame = new Vector2(crop.x + screen.x * crop.width, crop.y + screen.y * crop.height);
            if (!CameraView.Map(_overlay.GetMatrix(ToCapture), frame, out var at) || !_parts.HitsFocus(at.x, 1f - at.y))
            {
                _hud.Say(_parts.FocusClass == 0 ? "Inquadra un pezzo con il mirino" : "Tocca il pezzo evidenziato");
                return;
            }
            // Without tracking there is no world to put the vertices in.
            if (_rig != null && !ArRig.Tracking) { _hud.Say(ArRig.Hint()); return; }
            StartCoroutine(Extract());
        }

        IEnumerator Extract()
        {
            _extracting = true;
            float started = Time.unscaledTime;
            try
            {
                yield return null; // one frame to show the locked state before the work
                PartMesh part = null;
                try { part = _extractor.Extract(_parts, _readyView, _rig, new Rect(0f, 0f, 1f, 1f), transform); }
                catch (Exception e) { Debug.LogException(e); }

                if (part == null) _hud.Say("Contorno non chiaro, riprova più da vicino");
                else
                {
                    Keep(part);
                    if (_rig != null) _rig.Anchor(part);
                    _hud.Say(part.Name + (part.Depth == DepthSource.Plane ? ": mesh creata"
                        : part.Depth == DepthSource.Distance ? ": mesh creata, inclinazione stimata"
                        : ": mesh creata, distanza stimata"), 3f);
                }
                while (Time.unscaledTime - started < MinLock) yield return null;
            }
            finally { _extracting = false; }
        }

        // A second capture of the same part, in the same place, replaces the first.
        void Keep(PartMesh part)
        {
            for (int i = _meshes.Count - 1; i >= 0; i--)
            {
                var old = _meshes[i];
                float reach = 0.5f * Mathf.Max(old.LocalBounds.size.magnitude, part.LocalBounds.size.magnitude);
                if (old.PartClass != part.PartClass ||
                    Vector3.Distance(old.transform.position, part.transform.position) > reach) continue;
                _meshes.RemoveAt(i);
                ArRig.Remove(old);
            }
            _meshes.Add(part);
            _hud.ShowParts(_meshes, null);
            ShowMeshes();
        }

        void Straighten(Texture source)
        {
            int angle = testImage != null ? 0 : ((_cam.videoRotationAngle % 360) + 360) % 360;
            bool flip = testImage == null && _cam.videoVerticallyMirrored;
            bool swap = angle == 90 || angle == 270;
            int w = swap ? source.height : source.width, h = swap ? source.width : source.height;
            Resize(w, h);

            // Screen = Rotate(-angle) * Flip * camera, so camera = Flip * Rotate(angle) * screen.
            float c = Mathf.Round(Mathf.Cos(angle * Mathf.Deg2Rad)), s = Mathf.Round(Mathf.Sin(angle * Mathf.Deg2Rad));
            float sign = flip ? -1f : 1f;
            _upright.SetVector(UvX, new Vector4(c, -s, 0.5f - 0.5f * (c - s), 0f));
            _upright.SetVector(UvY, new Vector4(sign * s, sign * c, 0.5f - 0.5f * sign * (s + c), 0f));
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear && GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            _upright.SetFloat(ToGamma, linear ? 1f : 0f);
            Graphics.Blit(source, _live, _upright, 0);
        }

        // Buffers are replaced only between two inferences, because one of them is in use during it.
        void Resize(int w, int h)
        {
            if (_live == null || ((_live.width != w || _live.height != h) && !_busy)) Allocate(w, h);
        }

        void Allocate(int w, int h)
        {
            ReleaseBuffers();
            _live = NewFrame(w, h); _pending = NewFrame(w, h); _ready = NewFrame(w, h);
            int shortSide = Mathf.Max(4, Mathf.RoundToInt((float)LongSide * Mathf.Min(w, h) / Mathf.Max(w, h) / Multiple)) * Multiple;
            int iw = w >= h ? LongSide : shortSide, ih = w >= h ? shortSide : LongSide;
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
                _pendingView = CameraView.Of(_camera, _rig != null ? new Rect(0f, 0f, 1f, 1f) : Crop(_pending));
                float started = Time.realtimeSinceStartup;
                Graphics.Blit(_pending, _input);
                TextureConverter.ToTensor(_input, _tensor, new TextureTransform().SetCoordOrigin(CoordOrigin.TopLeft));
                _worker.Schedule(_tensor);
                var output = (Tensor<float>)_worker.PeekOutput();
                using (var cpu = await output.ReadbackAndCloneAsync())
                {
                    // Red light: the frame in flight is dropped, the mask the user tapped stays as it is.
                    if (_stopped || !Recognising) return;
                    float now = Time.realtimeSinceStartup, dt = Mathf.Clamp(now - _lastMaskTime, 0.005f, 0.25f);
                    _lastMaskTime = now;
                    _inferenceMs = Mathf.Lerp(_inferenceMs, (now - started) * 1000f, 0.1f);
                    _maskFps = Mathf.Lerp(_maskFps, 1f / dt, 0.1f);
                    _parts.Process(cpu.AsReadOnlySpan(), 0.5f, 0.5f, (float)_pending.width / _pending.height, dt);
                }
                for (int i = 0; i < 3; i++) { _prob[i].SetPixelData(_parts.Probabilities[i], 0); _prob[i].Apply(false); }
                _focus.SetPixelData(_parts.FocusMask, 0); _focus.Apply(false);
                (_ready, _pending) = (_pending, _ready);
                _readyView = _pendingView;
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
            string speed = showStats && _hasMask && _mode == AppMode.Scan ? $"{_maskFps:0} fps   {_inferenceMs:0} ms" : null;
            string hint = _rig != null ? ArRig.Hint() : _hint;
            _hud.Status(_error ?? (hint != null && speed != null ? hint + "\n" + speed : hint ?? speed));
            if (_live == null) return;

            var frame = _hasMask && (syncOverlayToFrame || !Recognising) ? _ready : _live;
            Rect crop = Crop(frame);
            if (_hud.Camera != null)
            {
                _hud.Camera.texture = frame;
                _hud.Camera.enabled = true;
                _hud.Camera.uvRect = crop;
            }
            _hud.Overlay.enabled = _hasMask;
            _hud.Overlay.uvRect = crop;
            // In AR the video is live and the mask a few frames old: turn it with the phone.
            var toCapture = _rig != null && _hasMask ? _readyView.FromScreenOf(CameraView.Of(_camera, crop)) : Matrix4x4.identity;
            _overlay.SetMatrix(ToCapture, toCapture);

            bool focused = _hasMask && _parts.FocusClass != 0;
            _focusStrength = Mathf.MoveTowards(_focusStrength, focused ? 1f : 0f, Time.deltaTime * 5f);
            _overlay.SetVector(View, new Vector4((float)frame.width / frame.height, Time.time, otherParts, meshDensity));
            if (_hasMask)
            {
                _overlay.SetVector(FocusFrame, new Vector4(_parts.CenterX, 1f - _parts.CenterY, _parts.AxisX, -_parts.AxisY));
                _overlay.SetVector(FocusInfo, new Vector4(_parts.FocusClass, _parts.FocusAge, _parts.Extent, _focusStrength));
            }

            Vector2 anchor = default, top = default;
            bool visible = focused && ToCanvas(_parts.CenterX, _parts.CenterY, toCapture, crop, out anchor)
                                   && ToCanvas(_parts.CenterX, _parts.Top, toCapture, crop, out top);
            _hud.Tag(_extracting ? "Estraggo la mesh..." : focused ? PartAnalyzer.Names[_parts.FocusClass] : "", visible, _extracting, anchor, top.y);
        }

        // Mask coordinates (0..1, top-left origin) to canvas coordinates centred on the screen.
        bool ToCanvas(float x, float y, in Matrix4x4 toCapture, Rect crop, out Vector2 at)
        {
            bool ok = CameraView.Map(toCapture.inverse, new Vector2(x, 1f - y), out var p);
            at = new Vector2(((p.x - crop.x) / crop.width - 0.5f) * _hud.Canvas.rect.width,
                             ((p.y - crop.y) / crop.height - 0.5f) * _hud.Canvas.rect.height);
            return ok;
        }

        Rect Crop(Texture frame) => _rig != null ? new Rect(0f, 0f, 1f, 1f)
            : CoverRect((float)frame.width / frame.height, (float)Screen.width / Screen.height);

        static Rect CoverRect(float frame, float screen)
        {
            if (frame > screen) { float w = screen / frame; return new Rect((1f - w) * 0.5f, 0f, w, 1f); }
            float h = frame / screen; return new Rect(0f, (1f - h) * 0.5f, 1f, h);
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
            if (_frame != null) Destroy(_frame);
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

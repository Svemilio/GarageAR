using System;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace GarageAR
{
    /// <summary>
    /// ARKit session built in code around the scene camera: camera frames, tracked points, anchors.
    /// The origin stays at zero with unit scale, so session space and world space are the same, in metres.
    /// </summary>
    public sealed class ArRig : MonoBehaviour
    {
        const float PointLife = 20f;   // seconds a tracked point is remembered after it was last seen
        const int MaxPoints = 6000;

        public Camera Camera { get; private set; }
        public bool HasFrame => _luma != null && _chroma != null;
        public static bool Tracking => ARSession.state == ARSessionState.SessionTracking;

        ARCameraManager _frames;
        ARCameraBackground _background;
        ARAnchorManager _anchors;
        ARRaycastManager _raycasts;
        ARPointCloudManager _clouds;
        Texture _luma, _chroma;
        Matrix4x4 _display = Matrix4x4.identity;
        readonly Dictionary<ulong, (Vector3 at, float seen)> _points = new Dictionary<ulong, (Vector3, float)>();
        readonly List<ulong> _old = new List<ulong>();
        readonly List<ARRaycastHit> _hits = new List<ARRaycastHit>();
        float _nextPrune;

        static readonly int LumaTex = Shader.PropertyToID("_LumaTex"), ChromaTex = Shader.PropertyToID("_ChromaTex"),
            Display = Shader.PropertyToID("_Display"), KitLuma = Shader.PropertyToID("_textureY"),
            KitChroma = Shader.PropertyToID("_textureCbCr");

        public static ArRig Create(Camera camera)
        {
            // Everything is wired while inactive: AR components look for each other as soon as they wake up.
            var root = new GameObject("AR");
            root.SetActive(false);
            var rig = root.AddComponent<ArRig>();
            rig.Camera = camera;

            var session = new GameObject("Session", typeof(ARSession), typeof(ARInputManager));
            session.transform.SetParent(root.transform, false);
            var origin = new GameObject("Origin");
            origin.transform.SetParent(root.transform, false);

            camera.transform.SetParent(origin.transform, false);
            camera.transform.localPosition = Vector3.zero;
            camera.transform.localRotation = Quaternion.identity;
            var driver = camera.gameObject.AddComponent<TrackedPoseDriver>();
            driver.positionInput = new InputActionProperty(new InputAction("Position", binding: "<HandheldARInputDevice>/devicePosition"));
            driver.rotationInput = new InputActionProperty(new InputAction("Rotation", binding: "<HandheldARInputDevice>/deviceRotation"));
            driver.ignoreTrackingState = true;
            rig._frames = camera.gameObject.AddComponent<ARCameraManager>();
            rig._frames.autoFocusRequested = true;
            rig._background = camera.gameObject.AddComponent<ARCameraBackground>();

            var xr = origin.AddComponent<XROrigin>();
            xr.Origin = origin;
            xr.CameraFloorOffsetObject = origin;
            xr.Camera = camera;
            xr.CameraYOffset = 0f;
            rig._anchors = origin.AddComponent<ARAnchorManager>();
            rig._raycasts = origin.AddComponent<ARRaycastManager>();
            rig._clouds = origin.AddComponent<ARPointCloudManager>();
            root.SetActive(true);
            return rig;
        }

        void OnEnable() => _frames.frameReceived += OnFrame;
        void OnDisable() => _frames.frameReceived -= OnFrame;

        void OnFrame(ARCameraFrameEventArgs args)
        {
            if (args.displayMatrix.HasValue) _display = args.displayMatrix.Value;
            var m = _background.material;
            if (m == null) return;
            _luma = m.GetTexture(KitLuma);
            _chroma = m.GetTexture(KitChroma);
        }

        /// <summary>Copies the current frame, cropped and rotated exactly as the screen shows it.</summary>
        public void CopyFrame(RenderTexture target, Material material)
        {
            material.SetTexture(LumaTex, _luma);
            material.SetTexture(ChromaTex, _chroma);
            material.SetMatrix(Display, _display);
            Graphics.Blit(null, target, material, 1);
        }

        void Update()
        {
            if (!Tracking) return;
            float now = Time.unscaledTime;
            foreach (var cloud in _clouds.trackables)
            {
                if (!cloud.positions.HasValue || !cloud.identifiers.HasValue) continue;
                var at = cloud.positions.Value; var id = cloud.identifiers.Value;
                for (int i = 0; i < at.Length && i < id.Length; i++)
                    if (_points.Count < MaxPoints || _points.ContainsKey(id[i]))
                        _points[id[i]] = (cloud.transform.TransformPoint(at[i]), now);
            }
            if (now < _nextPrune) return;
            _nextPrune = now + 1f;
            _old.Clear();
            foreach (var p in _points) if (now - p.Value.seen > PointLife) _old.Add(p.Key);
            foreach (ulong id in _old) _points.Remove(id);
        }

        /// <summary>World points ARKit is tracking, including those seen in the last seconds.</summary>
        public void CollectPoints(List<Vector3> into)
        {
            into.Clear();
            foreach (var p in _points.Values) into.Add(p.at);
        }

        /// <summary>Surface ARKit estimates under a screen point (0..1, bottom-left origin).</summary>
        public bool EstimateSurface(Vector2 screen, out Vector3 world)
        {
            world = default;
            if (!_raycasts.Raycast(new Vector2(screen.x * Screen.width, screen.y * Screen.height), _hits, TrackableType.PlaneEstimated)) return false;
            world = _hits[0].pose.position;
            return true;
        }

        /// <summary>Hangs the part on an ARKit anchor, which keeps it on the car while tracking refines.</summary>
        public async void Anchor(PartMesh part)
        {
            try
            {
                var t = part.transform;
                var result = await _anchors.TryAddAnchorAsync(new Pose(t.position, t.rotation));
                if (!result.status.IsSuccess()) { Debug.LogWarning("Garage AR: ancora non creata, la mesh resta in coordinate mondo"); return; }
                if (part == null) { Destroy(result.value.gameObject); return; } // replaced in the meantime
                result.value.destroyOnRemoval = false;
                t.SetParent(result.value.transform, true);
            }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>Removes a part together with its anchor.</summary>
        public static void Remove(PartMesh part)
        {
            var anchor = part.GetComponentInParent<ARAnchor>();
            Destroy(anchor != null ? anchor.gameObject : part.gameObject);
        }

        /// <summary>What the user should do while ARKit is not tracking. Null when all is well.</summary>
        public static string Hint()
        {
            if (Tracking) return null;
            switch (ARSession.notTrackingReason)
            {
                case NotTrackingReason.CameraUnavailable: return "Consenti l'uso della fotocamera nelle Impostazioni";
                case NotTrackingReason.ExcessiveMotion: return "Muovi il telefono più lentamente";
                case NotTrackingReason.InsufficientLight: return "Serve più luce";
                case NotTrackingReason.InsufficientFeatures: return "Inquadra una zona con più dettagli";
                case NotTrackingReason.Relocalizing: return "Torna dove eri per ritrovare la posizione";
                default: return "Muovi il telefono di lato per misurare lo spazio";
            }
        }
    }
}

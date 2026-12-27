using UnityEngine;

namespace GarageAR
{
    /// <summary>Where the camera was, and how it projected, when a frame was taken.</summary>
    public struct CameraView
    {
        public Pose Pose;
        public Matrix4x4 Projection;
        /// <summary>Part of the frame visible on screen. The whole frame in AR.</summary>
        public Rect Crop;

        public static CameraView Of(Camera camera, Rect crop) => new CameraView
        {
            Pose = new Pose(camera.transform.position, camera.transform.rotation),
            Projection = camera.projectionMatrix,
            Crop = crop
        };

        /// <summary>Frame point (0..1, TOP-left origin) to a camera ray (x, y, 1).</summary>
        public Vector2 FrameToRay(float x, float y)
        {
            float u = (x - Crop.x) / Crop.width, v = (1f - y - Crop.y) / Crop.height;
            return new Vector2((2f * u - 1f + Projection.m02) / Projection.m00, (2f * v - 1f + Projection.m12) / Projection.m11);
        }

        /// <summary>World point to camera ray and distance along the camera axis.</summary>
        public Vector2 WorldToRay(Vector3 world, out float depth)
        {
            Vector3 p = Quaternion.Inverse(Pose.rotation) * (world - Pose.position);
            depth = p.z;
            return p.z > 1e-4f ? new Vector2(p.x / p.z, p.y / p.z) : Vector2.positiveInfinity;
        }

        /// <summary>
        /// Maps screen points of <paramref name="now"/> to screen points of this view (homogeneous, 0..1,
        /// bottom-left origin). Exact for camera rotation; hand translation between two masks is negligible.
        /// </summary>
        public Matrix4x4 FromScreenOf(in CameraView now)
        {
            var flip = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)); // Unity looks along +z, projections along -z
            var turn = Matrix4x4.Rotate(Quaternion.Inverse(Pose.rotation) * now.Pose.rotation);
            return ToScreen(Projection) * flip * turn * flip * ToScreen(now.Projection).inverse;
        }

        static Matrix4x4 ToScreen(Matrix4x4 p)
        {
            var k = Matrix4x4.identity;
            k.m00 = 0.5f * p.m00; k.m02 = 0.5f * (p.m02 - 1f);
            k.m11 = 0.5f * p.m11; k.m12 = 0.5f * (p.m12 - 1f);
            k.m22 = -1f;
            return k;
        }

        /// <summary>Applies a matrix from <see cref="FromScreenOf"/>. False when the point is behind the camera.</summary>
        public static bool Map(in Matrix4x4 m, Vector2 p, out Vector2 q)
        {
            Vector3 h = m.MultiplyVector(new Vector3(p.x, p.y, 1f));
            q = h.z > 1e-4f ? new Vector2(h.x / h.z, h.y / h.z) : default;
            return h.z > 1e-4f;
        }
    }
}

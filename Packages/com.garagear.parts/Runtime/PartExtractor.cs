using System.Collections.Generic;
using UnityEngine;
using V2 = System.Numerics.Vector2;

namespace GarageAR
{
    /// <summary>Turns the highlighted mask into a mesh in world space. Runs once, on tap.</summary>
    public sealed class PartExtractor
    {
        const int Rows = 11;            // triangles across the part, roughly
        const int SurfaceGrid = 6;      // surface estimates per side of the part's box
        const float SurfaceWeight = 0.5f; // an estimate counts half of a tracked point

        readonly List<Vector3> _points = new List<Vector3>();

        /// <param name="view">Camera at the moment the mask was computed, not at the moment of the tap.</param>
        /// <param name="rig">Null without AR: the part is placed from its usual size.</param>
        public PartMesh Extract(PartAnalyzer parts, in CameraView view, ArRig rig, Rect screenCrop, Transform parent)
        {
            var frame = ShapeBuilder.Outline(parts.FocusField(), parts.Width, parts.Height);
            if (frame == null) return null;

            var outline = new List<V2>(frame.Count);
            foreach (var p in frame) { var r = view.FrameToRay(p.X, p.Y); outline.Add(new V2(r.x, r.y)); }
            Vector2 cell = view.FrameToRay(0f, 0f) - view.FrameToRay(0f, 1f / parts.Height);
            outline = ShapeBuilder.Resample(outline, Mathf.Abs(cell.y));
            ShapeBuilder.Smooth(outline, 4);

            var fit = DepthFit.Solve(outline, parts.FocusClass, Samples(outline, view, rig, screenCrop));

            var centre = V2.Zero;
            foreach (var p in outline) centre += p;
            centre /= outline.Count;
            Pose cam = view.Pose;
            Vector3 World(V2 ray) => cam.position + cam.rotation * (new Vector3(ray.X, ray.Y, 1f) * fit.Depth(ray));

            // Part frame: z along the plane normal, y as close as possible to vertical.
            Vector3 normal = cam.rotation * new Vector3(fit.A, fit.B, fit.C).normalized;
            Vector3 up = Mathf.Abs(normal.y) < 0.9f ? Vector3.up : cam.rotation * Vector3.up;
            var pose = new Pose(World(centre), Quaternion.LookRotation(normal, up));

            var flat = new List<V2>(outline.Count);
            var toPart = Quaternion.Inverse(pose.rotation);
            foreach (var p in outline) { Vector3 q = toPart * (World(p) - pose.position); flat.Add(new V2(q.x, q.y)); }
            float step = Mathf.Sqrt(Mathf.Abs(ShapeBuilder.SignedArea(flat))) / Rows;
            if (!(step > 1e-4f)) return null;

            var vertices = new List<V2>(); var triangles = new List<int>();
            ShapeBuilder.Triangulate(ShapeBuilder.Resample(flat, step), step, vertices, triangles);
            if (triangles.Count == 0) return null;
            var local = new Vector3[vertices.Count];
            for (int i = 0; i < local.Length; i++) local[i] = new Vector3(vertices[i].X, vertices[i].Y, 0f);
            Debug.Log($"Garage AR: {PartAnalyzer.Names[parts.FocusClass]}, {local.Length} vertici, {triangles.Count / 3} triangoli, " +
                      $"profondita' {fit.Source} ({fit.Points} punti), {fit.Depth(centre):0.00} m");
            return PartMesh.Create(parts.FocusClass, fit.Source, pose, local, triangles.ToArray(), parent);
        }

        List<DepthFit.Sample> Samples(List<V2> outline, in CameraView view, ArRig rig, Rect screenCrop)
        {
            var samples = new List<DepthFit.Sample>();
            if (rig == null) return samples;
            rig.CollectPoints(_points);
            foreach (var p in _points) Add(p, 1f, view);

            // Estimates start from the screen, so they use today's camera; the result is a world point either way.
            var now = CameraView.Of(rig.Camera, screenCrop);
            V2 min = outline[0], max = outline[0];
            foreach (var p in outline) { min = V2.Min(min, p); max = V2.Max(max, p); }
            var toNow = now.FromScreenOf(view);
            for (int y = 0; y < SurfaceGrid; y++)
                for (int x = 0; x < SurfaceGrid; x++)
                {
                    var ray = min + (max - min) * new V2((x + 0.5f) / SurfaceGrid, (y + 0.5f) / SurfaceGrid);
                    if (!ShapeBuilder.Contains(outline, ray)) continue;
                    var p = view.Projection;
                    var screen = new Vector2((ray.X * p.m00 - p.m02 + 1f) * 0.5f, (ray.Y * p.m11 - p.m12 + 1f) * 0.5f);
                    if (CameraView.Map(toNow, screen, out var s) && s.x > 0f && s.y > 0f && s.x < 1f && s.y < 1f &&
                        rig.EstimateSurface(s, out var world)) Add(world, SurfaceWeight, view);
                }
            return samples;

            void Add(Vector3 world, float weight, in CameraView from)
            {
                Vector2 r = from.WorldToRay(world, out float depth);
                var ray = new V2(r.x, r.y);
                if (depth > 0.05f && ShapeBuilder.Contains(outline, ray)) samples.Add(new DepthFit.Sample(ray, depth, weight));
            }
        }
    }
}

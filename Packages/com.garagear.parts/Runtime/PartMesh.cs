using UnityEngine;

namespace GarageAR
{
    /// <summary>
    /// One captured component: its own GameObject, mesh and material, placed in world space in metres.
    /// Local space: x right and y up on the part, z away from the camera that saw it.
    /// </summary>
    public sealed class PartMesh : MonoBehaviour
    {
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor"), Strength = Shader.PropertyToID("_Strength"),
            Reveal = Shader.PropertyToID("_Reveal"), Highlight = Shader.PropertyToID("_Highlight");

        public int PartClass { get; private set; }
        public string Name => PartAnalyzer.Names[PartClass];
        public DepthSource Depth { get; private set; }
        /// <summary>Shared vertices, outline first. The rendered mesh splits them to draw the wireframe.</summary>
        public Vector3[] Vertices { get; private set; }
        public int[] Triangles { get; private set; }
        public Bounds LocalBounds { get; private set; }

        public Color Color
        {
            get => _color;
            set { _color = value; _material.SetColor(BaseColor, value); }
        }
        public bool Selected { set => _material.SetFloat(Highlight, value ? 1f : 0f); }
        public float TargetStrength { get; set; } = 1f;

        Color _color = new Color(0.10f, 0.82f, 1f, 1f);
        Material _material;
        Mesh _mesh;
        float _reveal, _strength = 1f;

        public static PartMesh Create(int partClass, DepthSource depth, Pose pose, Vector3[] vertices, int[] triangles, Transform parent)
        {
            var go = new GameObject($"Mesh {PartAnalyzer.Names[partClass]}", typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(pose.position, pose.rotation);
            var part = go.AddComponent<PartMesh>();
            part.Build(partClass, depth, vertices, triangles);
            return part;
        }

        void Build(int partClass, DepthSource depth, Vector3[] vertices, int[] triangles)
        {
            PartClass = partClass; Depth = depth; Vertices = vertices; Triangles = triangles;
            float far = 1e-4f;
            foreach (var p in vertices) far = Mathf.Max(far, p.magnitude);
            int n = triangles.Length;
            var pos = new Vector3[n]; var corner = new Vector3[n]; var info = new Vector2[n]; var index = new int[n];
            for (int i = 0; i < n; i++)
            {
                pos[i] = vertices[triangles[i]];
                corner[i] = i % 3 == 0 ? Vector3.right : i % 3 == 1 ? Vector3.up : Vector3.forward;
                info[i] = new Vector2(pos[i].magnitude / far, Tone(i / 3));
                index[i] = i;
            }
            _mesh = new Mesh { name = name };
            _mesh.SetVertices(pos); _mesh.SetUVs(0, corner); _mesh.SetUVs(1, info);
            _mesh.SetTriangles(index, 0);
            _mesh.RecalculateNormals(); _mesh.RecalculateBounds();
            LocalBounds = _mesh.bounds;
            GetComponent<MeshFilter>().sharedMesh = _mesh;

            _material = new Material(Resources.Load<Shader>("GarageAR/PartMesh"));
            _material.SetColor(BaseColor, _color);
            _material.SetFloat(Reveal, 0f);
            var r = GetComponent<MeshRenderer>();
            r.sharedMaterial = _material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        /// <summary>Stable 0..1 shade per triangle, shared by the 3D mesh and its preview.</summary>
        public static float Tone(int triangle) => Mathf.Repeat(Mathf.Sin(triangle * 12.9898f) * 43758.5453f, 1f);

        void Update()
        {
            if (_reveal < 1f)
            {
                _reveal = Mathf.MoveTowards(_reveal, 1f, Time.deltaTime / 0.7f);
                _material.SetFloat(Reveal, _reveal);
            }
            _strength = Mathf.MoveTowards(_strength, TargetStrength, Time.deltaTime * 4f);
            _material.SetFloat(Strength, _strength);
        }

        void OnDestroy() { Destroy(_mesh); Destroy(_material); }
    }
}

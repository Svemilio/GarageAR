using UnityEngine;
using UnityEngine.UI;

namespace GarageAR
{
    /// <summary>Crisp rounded rectangle at any size: per-corner radius, border and soft top light.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class RoundedBox : MaskableGraphic
    {
        /// <summary>Canvas channels the shader reads.</summary>
        public const AdditionalCanvasShaderChannels Channels = AdditionalCanvasShaderChannels.TexCoord1 |
            AdditionalCanvasShaderChannels.TexCoord2 | AdditionalCanvasShaderChannels.TexCoord3;

        [SerializeField] Vector4 radii = Vector4.one * 24f; // top right, bottom right, top left, bottom left
        [SerializeField] Color borderColor = new Color(1f, 1f, 1f, 0.12f);
        [SerializeField] float borderWidth = 2f;
        [SerializeField, Range(0f, 0.3f)] float light = 0.02f;

        static Material s_material;

        public float Radius { set { radii = Vector4.one * value; SetVerticesDirty(); } }
        public Color BorderColor { get => borderColor; set { borderColor = value; SetVerticesDirty(); } }
        public float BorderWidth { set { borderWidth = value; SetVerticesDirty(); } }
        public float Light { set { light = value; SetVerticesDirty(); } }

        public override Material defaultMaterial
        {
            get
            {
                if (s_material == null)
                    s_material = new Material(Resources.Load<Shader>("GarageAR/RoundedBox")) { hideFlags = HideFlags.HideAndDontSave };
                return s_material;
            }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            if (r.width <= 0f || r.height <= 0f) return;
            Vector2 half = r.size * 0.5f, centre = r.center;
            Vector4 corner = Vector4.Min(radii, Vector4.one * Mathf.Min(half.x, half.y));
            // Vertex colours are converted by the canvas, extra channels are not.
            Color border = QualitySettings.activeColorSpace == ColorSpace.Linear ? borderColor.linear : borderColor;
            var extra = new Vector4(borderWidth, light, 0f, 0f);
            for (int i = 0; i < 4; i++)
            {
                var sign = new Vector2(i == 0 || i == 1 ? -1f : 1f, i == 0 || i == 3 ? -1f : 1f);
                Vector2 p = Vector2.Scale(half + Vector2.one, sign); // one unit of margin for the soft edge
                vh.AddVert(centre + p, color, new Vector4(p.x, p.y, half.x, half.y), corner, border, extra, Vector3.back, Vector4.zero);
            }
            vh.AddTriangle(0, 1, 2); vh.AddTriangle(2, 3, 0);
        }
    }
}

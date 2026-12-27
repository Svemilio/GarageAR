// Riquadro arrotondato per la UI: distanza con segno, raggio per angolo, bordo e sfumatura.
// I parametri arrivano dai vertici (RoundedBox.cs), quindi i riquadri si disegnano insieme.
Shader "GarageAR/RoundedBox"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        [HideInInspector] _StencilComp ("Stencil Comparison", Float) = 8
        [HideInInspector] _Stencil ("Stencil ID", Float) = 0
        [HideInInspector] _StencilOp ("Stencil Operation", Float) = 0
        [HideInInspector] _StencilWriteMask ("Stencil Write Mask", Float) = 255
        [HideInInspector] _StencilReadMask ("Stencil Read Mask", Float) = 255
        [HideInInspector] _ColorMask ("Color Mask", Float) = 15
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Stencil
        {
            Ref [_Stencil] Comp [_StencilComp] Pass [_StencilOp]
            ReadMask [_StencilReadMask] WriteMask [_StencilWriteMask]
        }
        Cull Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            float4 _ClipRect;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float4 box : TEXCOORD0;     // posizione dal centro (xy), semilati (zw)
                float4 radii : TEXCOORD1;   // alto destra, basso destra, alto sinistra, basso sinistra
                float4 border : TEXCOORD2;  // colore del bordo
                float4 extra : TEXCOORD3;   // spessore del bordo, schiarita in alto
            };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float4 box : TEXCOORD0;
                float4 radii : TEXCOORD1;
                float4 border : TEXCOORD2;
                float4 extra : TEXCOORD3;
                float2 local : TEXCOORD4;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color; o.box = v.box; o.radii = v.radii; o.border = v.border; o.extra = v.extra;
                o.local = v.vertex.xy;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float2 p = i.box.xy, b = i.box.zw;
                float2 side = p.x > 0.0 ? i.radii.xy : i.radii.zw;
                float r = p.y > 0.0 ? side.x : side.y;
                float2 q = abs(p) - b + r;
                float d = min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;
                float px = max(length(float2(ddx(p.x), ddy(p.y))) * 0.7071, 0.0001);

                float shape = saturate(0.5 - d / px);
                float inner = saturate(0.5 - (d + i.extra.x) / px);
                float4 fill = i.color;
                fill.rgb += i.extra.y * saturate(p.y / b.y * 0.5 + 0.5);
                float ring = (shape - inner) * i.border.a * i.color.a;
                float a = fill.a * shape;
                float4 col = float4(fill.rgb * a, a) * (1.0 - ring) + float4(i.border.rgb * ring, ring);
                #ifdef UNITY_UI_CLIP_RECT
                col *= UnityGet2DClipping(i.local, _ClipRect);
                #endif
                return col;
            }
            ENDHLSL
        }
    }
}

Shader "GarageAR/PartOverlay"
{
    Properties
    {
        [PerRendererData] _MainTex ("Frame", 2D) = "black" {}
        [HideInInspector] _StencilComp ("Stencil Comparison", Float) = 8
        [HideInInspector] _Stencil ("Stencil ID", Float) = 0
        [HideInInspector] _StencilOp ("Stencil Operation", Float) = 0
        [HideInInspector] _StencilWriteMask ("Stencil Write Mask", Float) = 255
        [HideInInspector] _StencilReadMask ("Stencil Read Mask", Float) = 255
        [HideInInspector] _ColorMask ("Color Mask", Float) = 15
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "PreviewType"="Plane" }
        Cull Off ZWrite Off ZTest Always Blend One SrcAlpha
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            #include "PartEffect.hlsl"

            // Dallo schermo di adesso al fotogramma su cui e' stata calcolata la maschera.
            float4x4 _ToCapture;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata_img v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float3 h = mul((float3x3)_ToCapture, float3(i.uv, 1.0));
                float2 uv = h.xy / max(h.z, 0.0001);
                float seen = step(0.0001, h.z) * step(0.0, min(uv.x, uv.y)) * step(max(uv.x, uv.y), 1.0);
                float4 col = GaragePartEffect(uv);
                #ifndef UNITY_COLORSPACE_GAMMA
                col = float4(GammaToLinearSpace(col.rgb), GammaToLinearSpaceExact(col.a));
                #endif
                return lerp(float4(0.0, 0.0, 0.0, 1.0), col, seen);
            }
            ENDHLSL
        }
    }
}

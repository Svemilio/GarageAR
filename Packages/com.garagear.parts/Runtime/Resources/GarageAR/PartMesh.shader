// Mesh di un componente nello spazio. _BaseColor e' per componente: da qui passera' il cambio colore.
Shader "GarageAR/PartMesh"
{
    Properties
    {
        _BaseColor ("Colore", Color) = (0.10, 0.82, 1, 1)
        _Fill ("Riempimento", Range(0, 1)) = 0.32
        _Strength ("Intensita'", Range(0, 1)) = 1
        _Reveal ("Comparsa", Range(0, 1)) = 1
        _Highlight ("Selezione", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZWrite Off ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Fill, _Strength, _Reveal, _Highlight;
            CBUFFER_END

            struct Attributes
            {
                float4 position : POSITION;
                float3 corner : TEXCOORD0;  // coordinate baricentriche
                float2 info : TEXCOORD1;    // distanza dal centro 0..1, tono della faccetta
            };
            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 corner : TEXCOORD0;
                float2 info : TEXCOORD1;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.position = TransformObjectToHClip(v.position.xyz);
                o.corner = v.corner; o.info = v.info;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 w = max(fwidth(i.corner), 0.0001);
                float3 e = smoothstep(w * 0.6, w * 1.8, i.corner);
                half wire = 1.0 - min(e.x, min(e.y, e.z));
                float edge = _Reveal * 1.2 - i.info.x;
                half shown = smoothstep(0.0, 0.08, edge);
                half front = shown * (1.0 - smoothstep(0.0, 0.25, edge)) * (1.0 - _Reveal);
                half pulse = _Highlight * (0.5 + 0.5 * sin(_Time.y * 4.0));
                half3 col = lerp(_BaseColor.rgb, half3(1, 1, 1), saturate(0.35 * wire + front + 0.35 * pulse));
                half a = _Fill * (0.7 + 0.6 * i.info.y) + 0.6 * wire + front + 0.2 * pulse;
                return half4(col, saturate(a) * shown * _Strength * _BaseColor.a);
            }
            ENDHLSL
        }
    }
}

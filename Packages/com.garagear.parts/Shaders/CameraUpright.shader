// Raddrizza il fotogramma della fotocamera e lo salva in valori gamma.
Shader "Hidden/GarageAR/CameraUpright"
{
    Properties { _MainTex ("Camera", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _UvX;     // riga 1 della trasformazione uv (xy = matrice, z = traslazione)
            float4 _UvY;     // riga 2
            float _ToGamma;  // 1 se il campionamento restituisce valori lineari

            float4 frag(v2f_img i) : SV_Target
            {
                float3 p = float3(i.uv, 1.0);
                float3 c = tex2D(_MainTex, float2(dot(_UvX.xyz, p), dot(_UvY.xyz, p))).rgb;
                return float4(_ToGamma > 0.5 ? LinearToGammaSpace(c) : c, 1.0);
            }
            ENDHLSL
        }
        // Fotogramma ARKit (YCbCr) nello stesso taglio e orientamento dello schermo, in valori gamma.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _LumaTex, _ChromaTex;
            float4x4 _Display;

            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = mul(float4(i.uv, 1.0, 1.0), _Display).xy;
                float y = tex2D(_LumaTex, uv).r;
                float2 c = tex2D(_ChromaTex, uv).rg - 0.5;
                return float4(saturate(y + float3(1.402 * c.y, -0.3441 * c.x - 0.7141 * c.y, 1.772 * c.x)), 1.0);
            }
            ENDHLSL
        }
    }
}

// Separable 9-tap Gaussian blur used by the pause menu backdrop.
// Two passes (horizontal then vertical) are applied at full resolution so the
// result is smooth instead of the old 1/24 downscale that produced blocky pixels.
Shader "Hidden/Phronesis/UiBackdropBlur"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BlurSize ("Blur Size", Float) = 1.0
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragH
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _BlurSize;

            fixed4 fragH(v2f_img i) : SV_Target
            {
                float2 d = float2(_MainTex_TexelSize.x * _BlurSize, 0.0);
                fixed4 c = tex2D(_MainTex, i.uv) * 0.2270270270;
                c += (tex2D(_MainTex, i.uv + d) + tex2D(_MainTex, i.uv - d)) * 0.1945945946;
                c += (tex2D(_MainTex, i.uv + d * 2.0) + tex2D(_MainTex, i.uv - d * 2.0)) * 0.1216216216;
                c += (tex2D(_MainTex, i.uv + d * 3.0) + tex2D(_MainTex, i.uv - d * 3.0)) * 0.0540540541;
                c += (tex2D(_MainTex, i.uv + d * 4.0) + tex2D(_MainTex, i.uv - d * 4.0)) * 0.0162162162;
                return c;
            }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragV
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _BlurSize;

            fixed4 fragV(v2f_img i) : SV_Target
            {
                float2 d = float2(0.0, _MainTex_TexelSize.y * _BlurSize);
                fixed4 c = tex2D(_MainTex, i.uv) * 0.2270270270;
                c += (tex2D(_MainTex, i.uv + d) + tex2D(_MainTex, i.uv - d)) * 0.1945945946;
                c += (tex2D(_MainTex, i.uv + d * 2.0) + tex2D(_MainTex, i.uv - d * 2.0)) * 0.1216216216;
                c += (tex2D(_MainTex, i.uv + d * 3.0) + tex2D(_MainTex, i.uv - d * 3.0)) * 0.0540540541;
                c += (tex2D(_MainTex, i.uv + d * 4.0) + tex2D(_MainTex, i.uv - d * 4.0)) * 0.0162162162;
                return c;
            }
            ENDCG
        }
    }

    Fallback Off
}

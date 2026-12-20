Shader "Phronesis/LightShaft"
{
    Properties
    {
        _Color ("Color", Color) = (1, 0.92, 0.82, 1)
        _Intensity ("Intensity", Float) = 1
        _EdgeSoftness ("Edge Softness", Float) = 1.35
        _LengthFade ("Length Fade", Float) = 0.55
        _Bands ("Bands", Float) = 0.12
        _BandSpeed ("Band Speed", Float) = 0.55
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderPipeline" = "UniversalPipeline"
        }

        // Soft additive light column: `SrcAlpha One` brightens the scene by the
        // beam's own alpha, so the shaft reads as real light over this neon
        // background instead of a flat pale overlay. ZTest Always keeps the
        // beams readable from this side-view camera, where most of the level
        // sits behind ceiling and arch geometry: a god ray is seen through the
        // roof, not cut off by it.
        Blend SrcAlpha One
        ZWrite Off
        Cull Off
        ZTest Always

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Intensity;
                float _EdgeSoftness;
                float _LengthFade;
                float _Bands;
                float _BandSpeed;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                // uv.x goes across the beam, uv.y from source (0) to the end (1).
                float across = abs(input.uv.x * 2.0 - 1.0);
                float edge = pow(saturate(1.0 - across), _EdgeSoftness);

                // A broad, fairly solid core keeps the shaft readable over the
                // very bright neon background; only the outer 20% softens out.
                float core = saturate(edge * 1.45);

                float along = pow(saturate(1.0 - input.uv.y), _LengthFade);
                float bands = 1.0 - _Bands * (0.5 + 0.5 * sin(input.uv.y * 17.0 - _Time.y * _BandSpeed));

                float alpha = core * along * bands * _Color.a * _Intensity;
                return half4(_Color.rgb, saturate(alpha));
            }
            ENDHLSL
        }
    }

    Fallback Off
}

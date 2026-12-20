// Stylised transparent water for the URP Forward+ pipeline.
//
// The game camera is a straight-on 2.5D perspective camera, so the top of the
// volume is seen edge-on: the visible faces are the front and sides. The colour
// runs a vertical gradient through the object (local Y), animated caustic bands
// and a bright waterline keep it moving, and a stylised sun glint (plus real
// point-light speculars) makes it read as wet and shiny without relying on the
// scene sun, which is at zero intensity at night.
//
// Everything is procedural - no textures, no reflection probes, no scene data.
Shader "Phronesis/Water Gradient"
{
    Properties
    {
        [Header(Water)]
        _ShallowColor ("Shallow Color", Color) = (0.22, 0.68, 0.88, 0.30)
        _DeepColor ("Deep Color", Color) = (0.01, 0.13, 0.34, 0.88)
        _GradientOffset ("Gradient Offset (local Y)", Float) = -0.5
        _GradientRange ("Gradient Range", Float) = 1.0
        [Range(0, 1)] _Opacity ("Opacity", Float) = 1.0

        [Header(Waves)]
        _WaveScale ("Wave Scale", Float) = 2.0
        _WaveSpeed ("Wave Speed", Float) = 0.55
        [Range(0, 1)] _WaveStrength ("Wave Strength", Float) = 0.28
        [Range(0, 1)] _CausticStrength ("Caustic Strength", Float) = 0.35

        [Header(Highlights)]
        _SpecularColor ("Specular Color", Color) = (0.90, 0.98, 1.0, 1.0)
        [Range(0, 4)] _SpecularStrength ("Specular Strength", Float) = 1.1
        [Range(0, 3)] _GlintStrength ("Sun Glint Strength", Float) = 0.8
        [Range(0, 1)] _Smoothness ("Smoothness", Float) = 0.90
        _FresnelPower ("Fresnel Power", Float) = 3.5
        [Range(0, 2)] _FresnelStrength ("Fresnel Strength", Float) = 0.4
        [Range(0, 1)] _Ambient ("Self Illumination", Float) = 0.12

        // Kept for the shared BuildingDarkness dimmer, which writes _BaseColor
        // through a material property block. White by default.
        [HideInInspector] _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "WaterForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex WaterVert
            #pragma fragment WaterFrag
            #pragma multi_compile_fog
            #pragma multi_compile _ _ADDITIONAL_LIGHTS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _ShallowColor;
                float4 _DeepColor;
                float4 _SpecularColor;
                float4 _BaseColor;
                float _GradientOffset;
                float _GradientRange;
                float _Opacity;
                float _WaveScale;
                float _WaveSpeed;
                float _WaveStrength;
                float _CausticStrength;
                float _SpecularStrength;
                float _GlintStrength;
                float _Smoothness;
                float _FresnelPower;
                float _FresnelStrength;
                float _Ambient;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionOS : TEXCOORD2;
                float fogFactor : TEXCOORD3;
            };

            Varyings WaterVert(Attributes input)
            {
                Varyings output;

                VertexPositionInputs positions = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = positions.positionCS;
                output.positionWS = positions.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionOS = input.positionOS.xyz;
                output.fogFactor = ComputeFogFactor(positions.positionCS.z);

                return output;
            }

            // Sum of a few travelling sine waves. Their gradient tilts the
            // surface normal, so the light glints slide across the water.
            float3 WaveNormal(float2 p, float time)
            {
                float2 dir1 = normalize(float2(1.0, 0.55));
                float2 dir2 = normalize(float2(-0.65, 1.0));

                float2 slope = float2(0.0, 0.0);
                slope += dir1 * (cos(dot(p, dir1) * (_WaveScale * 3.1) + time * (_WaveSpeed * 2.0)) * 0.55);
                slope += dir2 * (cos(dot(p, dir2) * (_WaveScale * 4.3) - time * (_WaveSpeed * 1.6)) * 0.35);
                slope += float2(cos(p.x * (_WaveScale * 7.0) + time * (_WaveSpeed * 2.7)),
                                cos(p.y * (_WaveScale * 6.4) - time * (_WaveSpeed * 2.1))) * 0.18;

                return normalize(float3(-slope.x, 1.0, -slope.y));
            }

            half4 WaterFrag(Varyings input) : SV_Target
            {
                float time = _Time.y;
                float3 normalWS = normalize(input.normalWS);
                float3 viewDir = SafeNormalize(GetWorldSpaceViewDir(input.positionWS));
                float upness = saturate(normalWS.y);

                // The top ripples with the summed waves; the front and side
                // walls get a small travelling wobble so their speculars move
                // too (otherwise they would be static flat colour).
                float3 wave = WaveNormal(input.positionWS.xz, time);
                float3 wobble = float3(
                    sin(input.positionWS.y * 2.7 + time * 1.7) * 0.14 +
                    sin(input.positionWS.x * 1.3 - time * 2.1) * 0.10,
                    0.0,
                    sin(input.positionWS.x * 1.9 + time * 1.3) * 0.12 +
                    sin(input.positionWS.y * 3.1 - time * 1.1) * 0.07);

                normalWS = normalize(lerp(normalize(normalWS + wobble), wave, upness));

                // Vertical gradient through the mesh: 0 at the bottom, 1 at the top.
                float depthT = saturate((input.positionOS.y - _GradientOffset) / max(0.0001, _GradientRange));
                float4 water = lerp(_DeepColor, _ShallowColor, depthT);
                water.rgb *= _BaseColor.rgb;

                float facing = saturate(dot(normalWS, viewDir));
                float fresnel = pow(1.0 - facing, _FresnelPower);

                float3 color = water.rgb * (1.0 + _Ambient * (0.4 + 0.6 * depthT));

                // Stylised sun glints. A fixed "sun" direction with a component
                // towards the camera means the front wall glints even though the
                // scene directional light is off.
                float3 sunDir = normalize(float3(-0.45, 0.78, -0.65));
                float3 halfDir = SafeNormalize(sunDir + viewDir);
                float ndh = saturate(dot(normalWS, halfDir));
                float gloss = lerp(24.0, 900.0, _Smoothness);
                float tight = pow(ndh, gloss);
                float wide = pow(ndh, gloss * 0.10);
                float glints = tight * 1.0 + wide * 0.20;
                color += _SpecularColor.rgb * glints * _SpecularStrength * _GlintStrength;

                // Slow caustic bands just under the surface.
                float band = sin(input.positionWS.y * 6.0 - time * 2.2 + input.positionWS.x * 0.7) *
                             sin(input.positionWS.y * 3.4 + time * 1.6 - input.positionWS.x * 1.1);
                float caustic = pow(saturate(band * 0.5 + 0.5), 6.0) * smoothstep(0.15, 0.95, depthT);
                color += water.rgb * caustic * _CausticStrength;

                // Bright waterline - the lit top edge of the surface.
                float waterline = pow(saturate(depthT), 18.0);
                color += _SpecularColor.rgb * waterline * _SpecularStrength * 0.25;

                color += _SpecularColor.rgb * fresnel * _FresnelStrength * 0.3;

                // Real scene lights give local coloured glints (lanterns, neon).
                // Their URP colour already contains the huge authored intensity,
                // so it is saturated to keep the water from turning white.
                #if defined(_ADDITIONAL_LIGHTS)
                uint lightCount = GetAdditionalLightsCount();
                for (uint index = 0u; index < lightCount; index++)
                {
                    Light light = GetAdditionalLight(index, input.positionWS);
                    float3 lightHalf = SafeNormalize(light.direction + viewDir);
                    float lightNdl = saturate(dot(normalWS, light.direction));
                    float lightSpec = pow(saturate(dot(normalWS, lightHalf)), gloss) * _SpecularStrength;

                    float3 tint = saturate(light.color);
                    color += tint * (lightNdl * 0.12 + lightSpec * 0.25) * light.distanceAttenuation;
                }
                #endif

                float alpha = water.a * _Opacity;
                alpha = saturate(alpha + waterline * 0.12 + glints * 0.12 + fresnel * 0.15);

                color = MixFog(color, input.fogFactor);
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }

    Fallback "Universal Render Pipeline/Unlit"
}

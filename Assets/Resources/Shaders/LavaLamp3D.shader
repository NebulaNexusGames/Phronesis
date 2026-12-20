// True 3D lava lamp material. Unlike the 2D UI shader this one is opaque with
// back-face culling and depth writes, so an object wearing it reads as a solid
// volume: you never see its inside. The metaballs live in object space, which
// gives real three-dimensional churning blobs instead of a flat pattern, and the
// same asset works on any mesh (cube, sphere, crystal, architecture).
Shader "Phronesis/Lava Lamp 3D"
{
    Properties
    {
        _BackgroundColor ("Background Colour", Color) = (0.015, 0.015, 0.02, 1)
        _ColorA ("Blob Colour 1", Color) = (0.08, 0.09, 0.10, 1)
        _ColorB ("Blob Colour 2", Color) = (0.38, 0.40, 0.44, 1)
        _FlowSpeed ("Flow Speed", Float) = 0.35
        _Scale ("Blob Scale", Float) = 1.5
        _Wobble ("Chaos", Range(0, 1.5)) = 0.6
        _Threshold ("Blob Threshold", Range(0.2, 6)) = 1.65
        _Softness ("Blob Softness", Range(0.01, 1.5)) = 0.5
        _Brightness ("Brightness (HDR bloom)", Range(0, 4)) = 1
        _RimColor ("Rim Colour", Color) = (0.55, 0.10, 0.20, 1)
        _RimPower ("Rim Power", Range(0.5, 8)) = 3
        _RimStrength ("Rim Strength", Range(0, 2)) = 0.35
        _LavaPanelOrigin ("Shared Projection Panel", Vector) = (0, 0, 0, 0)
        _LavaPanelSize ("Shared Projection Panel Size", Vector) = (4, 4, 4, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "LavaLamp3D"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Cull Back
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BackgroundColor;
                half4 _ColorA;
                half4 _ColorB;
                half4 _RimColor;
                float _FlowSpeed;
                float _Scale;
                float _Wobble;
                float _Threshold;
                float _Softness;
                float _Brightness;
                float _RimPower;
                float _RimStrength;
                float4 _LavaPanelOrigin;
                float4 _LavaPanelSize;
            CBUFFER_END

            // Global clock fed by LavaLampMaterial.Tick. Declared outside the
            // per-material buffer so the shader compiles and the lava keeps
            // flowing on unscaled time (it must not freeze in the pause menu).
            float _LavaTime;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 position : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 viewDirWS : TEXCOORD2;
            };

            float hash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float valueNoise3(float3 p)
            {
                float3 cell = floor(p);
                float3 f = frac(p);
                float3 u = f * f * (3.0 - 2.0 * f);

                float n000 = hash31(cell);
                float n100 = hash31(cell + float3(1, 0, 0));
                float n010 = hash31(cell + float3(0, 1, 0));
                float n110 = hash31(cell + float3(1, 1, 0));
                float n001 = hash31(cell + float3(0, 0, 1));
                float n101 = hash31(cell + float3(1, 0, 1));
                float n011 = hash31(cell + float3(0, 1, 1));
                float n111 = hash31(cell + float3(1, 1, 1));

                float nx00 = lerp(n000, n100, u.x);
                float nx10 = lerp(n010, n110, u.x);
                float nx01 = lerp(n001, n101, u.x);
                float nx11 = lerp(n011, n111, u.x);

                return lerp(lerp(nx00, nx10, u.y), lerp(nx01, nx11, u.y), u.z);
            }

            float fbm3(float3 p)
            {
                float value = 0.0;
                float amplitude = 0.5;
                for (int octave = 0; octave < 3; octave++)
                {
                    value += amplitude * valueNoise3(p);
                    p = p * 2.03 + float3(17.13, 9.37, 5.71);
                    amplitude *= 0.5;
                }
                return value;
            }

            v2f vert(appdata v)
            {
                v2f o;
                VertexPositionInputs positions = GetVertexPositionInputs(v.vertex.xyz);
                o.position = positions.positionCS;
                o.worldPos = positions.positionWS;
                o.normalWS = TransformObjectToWorldNormal(v.normal);
                o.viewDirWS = GetWorldSpaceViewDir(positions.positionWS);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                // _LavaTime is set every frame by LavaLampMaterial.Tick with the
                // unscaled clock, so the lava keeps flowing while paused.
                float t = _LavaTime * _FlowSpeed;

                // Map each invisible projection panel into a stable compact
                // volume. This keeps the animated blobs visible on tall models
                // and makes overlapping parts of one character share the field.
                float3 panelSize = max(_LavaPanelSize.xyz, float3(0.01, 0.01, 0.01));
                float3 p = ((i.worldPos - _LavaPanelOrigin.xyz) / panelSize) * (1.2 * _Scale);

                // Animated 3D domain warp: the blob field itself churns in space.
                float3 warp = float3(
                    fbm3(p * 0.9 + float3(t * 0.29, -t * 0.23, t * 0.19)),
                    fbm3(p * 0.9 + float3(5.2, 1.7, 2.9) - t * 0.27),
                    fbm3(p * 0.9 + float3(1.3, 7.4, 3.1) + t * 0.21)) - 0.5;

                float3 q = p + warp * _Wobble * 2.0;

                float wobble = fbm3(q * 1.7 + float3(t * 0.17, -t * 0.13, t * 0.11)) - 0.5;

                float field = 0.0;
                float bestA = 0.0;
                float bestB = 0.0;

                // Nine volumetric metaballs drifting through the object.
                [unroll]
                for (int blob = 0; blob < 9; blob++)
                {
                    float fi = (float)blob;
                    float phaseA = fi * 2.39996;
                    float phaseB = fi * 1.71717;
                    float phaseC = fi * 3.11777;

                    float3 center = float3(sin(phaseA), cos(phaseB), sin(phaseC)) * 0.4;
                    center += float3(
                        sin(t * (0.21 + fi * 0.023) + phaseA),
                        cos(t * (0.17 + fi * 0.019) + phaseB),
                        sin(t * (0.19 + fi * 0.017) + phaseC)) * 0.28;

                    float radius = 0.21
                        + 0.05 * sin(fi * 2.71 + t * 0.24)
                        + 0.025 * sin(fi * 5.3 - t * 0.19);

                    float3 d = q - center;
                    d.x *= 0.82 + 0.18 * sin(fi * 1.93 + t * 0.11);
                    d.y *= 0.82 + 0.18 * cos(fi * 2.17 - t * 0.13);
                    d.z *= 0.82 + 0.18 * sin(fi * 2.53 + t * 0.09);

                    float dist = length(d) * (1.0 + wobble * (0.30 + 0.07 * sin(fi * 3.7)));
                    float influence = (radius * radius) / (dist * dist + 0.002);

                    field += influence;
                    if ((blob % 2) == 0) bestA = max(bestA, influence);
                    else bestB = max(bestB, influence);
                }

                float mask = smoothstep(_Threshold, _Threshold + _Softness, field);

                float colourMix = smoothstep(-0.30, 0.30, bestB - bestA);
                half3 blobColour = lerp(_ColorA.rgb, _ColorB.rgb, colourMix);

                float aura = smoothstep(_Threshold * 0.35, _Threshold, field) * 0.22;
                half3 colour = _BackgroundColor.rgb * (1.0 - aura) + blobColour * aura;
                colour = lerp(colour, blobColour, mask);

                // A thin view-dependent rim keeps curved solids readable without
                // lighting; interior faces never show because the pass is opaque.
                float3 normalWS = normalize(i.normalWS);
                float3 viewDirWS = normalize(i.viewDirWS);
                float rim = pow(saturate(1.0 - saturate(dot(normalWS, viewDirWS))), _RimPower);
                colour += _RimColor.rgb * rim * _RimStrength;

                return half4(colour * _Brightness, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 position : SV_POSITION;
            };

            v2f vert(appdata v)
            {
                v2f o;
                float3 positionWS = TransformObjectToWorld(v.vertex.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normal);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));

            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif

                o.position = positionCS;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // Depth and normal prepasses keep the opaque lava solid for depth-based
        // effects (SSAO, decals, depth of field) exactly like a lit surface.
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct appdata
            {
                float4 vertex : POSITION;
            };

            struct v2f
            {
                float4 position : SV_POSITION;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.position = TransformObjectToHClip(v.vertex.xyz);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 position : SV_POSITION;
                float3 normalWS : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.position = TransformObjectToHClip(v.vertex.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normal);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                return half4(normalize(i.normalWS), 0.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}

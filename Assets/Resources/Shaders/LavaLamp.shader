// Chaotic lava-lamp surface used by menu/pause windows, button hover and the
// loading screen. The shapes are formless, smoothly merging blobs (metaballs)
// that are distorted by animated domain-warp noise, so there are no corners or
// hard edges anywhere. Three colours drive the look: a background colour plus
// two blob colours; each blob belongs to one of the two blob colours.
// The shader stays unlit and purely 2D, and works on UI images and meshes.
Shader "Phronesis/Lava Lamp"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite / Texture", 2D) = "white" {}
        _BackgroundColor ("Background Colour", Color) = (0.045, 0.004, 0.008, 1)
        _ColorA ("Blob Colour 1", Color) = (1, 0.12, 0.02, 1)
        _ColorB ("Blob Colour 2", Color) = (1, 0.42, 0.06, 1)
        _Alpha ("Alpha", Range(0, 1)) = 1
        _FlowSpeed ("Flow Speed", Float) = 0.35
        _Scale ("Blob Scale", Float) = 1.5
        _Wobble ("Chaos", Range(0, 1.5)) = 0.6
        _Threshold ("Blob Threshold", Range(0, 4)) = 1.65
        _Softness ("Blob Softness", Range(0.01, 1.5)) = 0.5
        _Aspect ("Horizontal Stretch", Range(0.25, 4)) = 1.65
        [ToggleUI] _UseVertexColor ("Use Vertex Colour", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "LavaLamp"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _BackgroundColor;
            half4 _ColorA;
            half4 _ColorB;
            half _Alpha;
            float _FlowSpeed;
            float _Scale;
            float _Wobble;
            float _Threshold;
            float _Softness;
            float _Aspect;
            float _UseVertexColor;
            float _LavaTime;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 position : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.screenPos = ComputeScreenPos(o.position);
                return o;
            }

            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 345.45));
                p += dot(p, p + 34.345);
                return frac(p.x * p.y);
            }

            float valueNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);

                float a = hash21(cell);
                float b = hash21(cell + float2(1.0, 0.0));
                float c = hash21(cell + float2(0.0, 1.0));
                float d = hash21(cell + float2(1.0, 1.0));

                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float fbm(float2 p)
            {
                float value = 0.0;
                float amplitude = 0.5;
                for (int octave = 0; octave < 4; octave++)
                {
                    value += amplitude * valueNoise(p);
                    p = p * 2.03 + float2(17.13, 9.37);
                    amplitude *= 0.5;
                }
                return value;
            }

            half4 frag(v2f i) : SV_Target
            {
                // The sprite/alpha only masks the lava to the UI element. The
                // lava field itself lives in canvas/screen space, so every menu
                // window and button shows a slice of the same flowing surface
                // instead of repeating a separate pattern per object.
                half4 tex = tex2D(_MainTex, i.uv);

                float2 screenUv = i.screenPos.xy / max(i.screenPos.w, 0.0001);
                float2 p = (screenUv - 0.5) * _Scale;
                p.x *= _Aspect;
                // Unscaled clock: the pause menu sets Time.timeScale to zero,
                // where Unity's built-in _Time would freeze the lava.
                float t = _LavaTime * _FlowSpeed;

                // Animated domain warp bends the whole blob field; this is what
                // makes the shapes churn and lose any circular regularity.
                float2 warp = float2(
                    fbm(p * 0.9 + float2(t * 0.29, -t * 0.23)),
                    fbm(p * 0.9 + float2(5.2, 1.7) - t * 0.27)) - 0.5;

                float2 q = p + warp * _Wobble * 2.0;

                // One more noise field wobbles every blob radius, so the edges
                // are always irregular and never form a clean circle.
                float wobble = fbm(q * 1.7 + float2(t * 0.17, -t * 0.13)) - 0.5;

                float field = 0.0;
                float bestA = 0.0;
                float bestB = 0.0;

                // Nine drifting metaballs. Their soft fields add up, so nearby
                // blobs stretch and merge into one formless shape.
                [unroll]
                for (int blob = 0; blob < 9; blob++)
                {
                    float fi = (float)blob;
                    float phaseA = fi * 2.39996;
                    float phaseB = fi * 1.71717;

                    float2 center = float2(sin(phaseA), cos(phaseB)) * 0.83;
                    center += float2(
                        sin(t * (0.21 + fi * 0.023) + phaseA),
                        cos(t * (0.17 + fi * 0.019) + phaseB)) * 0.34;

                    float radius = 0.17
                        + 0.055 * sin(fi * 2.71 + t * 0.24)
                        + 0.025 * sin(fi * 5.3 - t * 0.19);

                    float2 d = q - center;
                    d.x *= 0.82 + 0.18 * sin(fi * 1.93 + t * 0.11);
                    d.y *= 0.82 + 0.18 * cos(fi * 2.17 - t * 0.13);

                    float dist = length(d) * (1.0 + wobble * (0.30 + 0.07 * sin(fi * 3.7)));
                    float influence = (radius * radius) / (dist * dist + 0.002);

                    field += influence;
                    if ((blob % 2) == 0) bestA = max(bestA, influence);
                    else bestB = max(bestB, influence);
                }

                float mask = smoothstep(_Threshold, _Threshold + _Softness, field);

                // Blobs alternate between the two colours; the narrow smooth
                // band only softens the border where two different blobs meet.
                float colourMix = smoothstep(-0.30, 0.30, bestB - bestA);
                half3 blobColour = lerp(_ColorA.rgb, _ColorB.rgb, colourMix);

                // A faint unlit aura around the blobs keeps them soft against
                // the background without faking depth or lighting.
                float aura = smoothstep(_Threshold * 0.35, _Threshold, field) * 0.22;
                half3 colour = _BackgroundColor.rgb * (1.0 - aura) + blobColour * aura;
                colour = lerp(colour, blobColour, mask);

                half4 tint = lerp(half4(1, 1, 1, 1), i.color, _UseVertexColor);
                colour *= tint.rgb;

                // Texture RGB is deliberately ignored: the object's silhouette
                // (alpha) masks the lava while its own colour stays outside.
                half alpha = saturate(_Alpha * tex.a * tint.a);
                return half4(colour, alpha);
            }
            ENDCG
        }
    }

    Fallback Off
}

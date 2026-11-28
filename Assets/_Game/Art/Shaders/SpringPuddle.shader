Shader "TanShadow/Spring Puddle"
{
    Properties
    {
        _ClearColor("Shallow water tint", Color) = (0.15, 0.34, 0.34, 1)
        _SkyColor("Sky reflection tint", Color) = (0.49, 0.72, 0.76, 1)
        _Nits("Water brightness", Float) = 860
    }
    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Name "Shallow Water"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"
            #include "Assets/_Game/Art/Materials/SpringStyle/SpringEnvironmentStyle.hlsl"

            float4 _ClearColor;
            float4 _SkyColor;
            float _Nits;
            float4 _SpringPuddleHits[8];

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionRWS : TEXCOORD0;
                float shore : TEXCOORD1;
            };

            Varyings Vert(Attributes vertex)
            {
                Varyings output;
                output.positionRWS = TransformObjectToWorld(vertex.positionOS);
                output.positionCS = TransformWorldToHClip(output.positionRWS);
                output.shore = vertex.uv.x;
                return output;
            }

            float WaterHash(float2 cell)
            {
                float3 hash = frac(cell.xyx * float3(.1031, .1099, .0973));
                hash += dot(hash, hash.yzx + 19.19);
                return frac((hash.x + hash.y) * hash.z);
            }

            float WaterNoise(float2 position)
            {
                float2 cell = floor(position);
                float2 f = frac(position);
                f = f * f * (3 - 2 * f);
                return lerp(
                    lerp(WaterHash(cell), WaterHash(cell + float2(1, 0)), f.x),
                    lerp(WaterHash(cell + float2(0, 1)), WaterHash(cell + 1), f.x), f.y);
            }

            float4 Frag(Varyings input) : SV_Target
            {
                const float shore = saturate(input.shore);
                clip(shore - 0.002);
                const float2 world = GetAbsolutePositionWS(input.positionRWS).xz;
                const float t = _TimeParameters.x;
                // Domain-warped world-space noise avoids a repeating pattern across puddles.
                const float2 drift = world * 1.83 + float2(.070, -.047) * t;
                const float soft = WaterNoise(drift);
                const float2 detail = float2(dot(world, float2(3.4, 2.1)), dot(world, float2(-1.5, 4.2)))
                                      + float2(-.11, .070) * t + soft * 1.35;
                const float2 wind = 2 * float2(WaterNoise(detail), WaterNoise(detail + float2(13.7, 41.2))) - 1;
                const float3 normal = normalize(float3(wind.x * .031, 1, wind.y * .031));
                const float3 view = normalize(GetWorldSpaceViewDir(input.positionRWS));
                const float fresnel = pow(1 - saturate(dot(normal, view)), 3.15);
                const float streak = smoothstep(.29, .78, soft * .65 + (.5 + wind.x * .5) * .35);
                float3 color = lerp(_ClearColor.rgb, _SkyColor.rgb, saturate(.13 + fresnel * .75 + streak * .095));
                float ripples = 0;
                [unroll] for (int i = 0; i < 8; i++)
                {
                    float age = t - _SpringPuddleHits[i].z;
                    float strength = _SpringPuddleHits[i].w;
                    if (strength <= 0 || age < 0 || age >= .68) continue;
                    float distanceToHit = distance(world, _SpringPuddleHits[i].xy);
                    float radius = 0.055 + age * lerp(.72, 1.13, strength);
                    float main = 1 - smoothstep(.014, .048, abs(distanceToHit - radius));
                    float trailing = 1 - smoothstep(.012, .027, abs(distanceToHit - max(0., radius - .105)));
                    float life = saturate(age * 18) * (1 - smoothstep(.12, .68, age));
                    ripples = max(ripples, (main + trailing * .36 * saturate(age * 7)) * life * strength);
                }
                color += float3(.39, .65, .62) * ripples;
                float alpha = shore * saturate(.50 + fresnel * .36 + ripples * .17);
                return float4(SpringStyleColor(color) * (_Nits * GetCurrentExposureMultiplier()), alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}


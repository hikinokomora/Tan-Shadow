// Текст «голоса звезды»: проступает и исчезает снизу вверх по шуму, как выгорающая бумага, но без огня.
// _Reveal 0→1 — текст проступает; _Erase 0→1 — фон «съедает» текст тем же фронтом.
// Фронт идёт по полосе экрана [_BandBottom; _BandTop] (пиксели), общей для всех строк, — композиция выгорает целиком.
Shader "ShadowTan/UI/StarBurnText"
{
    Properties
    {
        [PerRendererData] _MainTex ("Font Texture", 2D) = "white" {}
        _Reveal ("Reveal", Range(0, 1)) = 0
        _Erase ("Erase", Range(0, 1)) = 0
        _BandBottom ("Band Bottom (px)", Float) = 0
        _BandTop ("Band Top (px)", Float) = 1080
        _NoiseScale ("Noise Scale (per screen height)", Float) = 9
        _NoiseAmount ("Noise Amount", Range(0, 1)) = 0.45
        _Edge ("Edge Softness", Range(0.001, 0.5)) = 0.06

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screen : TEXCOORD1;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float _Reveal, _Erase, _BandBottom, _BandTop, _NoiseScale, _NoiseAmount, _Edge;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                o.screen = ComputeScreenPos(o.pos);
                return o;
            }

            float hash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float valueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = hash(i);
                float b = hash(i + float2(1, 0));
                float c = hash(i + float2(0, 1));
                float d = hash(i + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float fbm(float2 p)
            {
                float sum = 0.0, amp = 0.5;
                for (int k = 0; k < 4; k++)
                {
                    sum += valueNoise(p) * amp;
                    p *= 2.03;
                    amp *= 0.5;
                }
                return sum / 0.9375;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 col = i.color;
                col.a *= tex2D(_MainTex, i.uv).a;

                float2 px = i.screen.xy / i.screen.w * _ScreenParams.xy;
                float y01 = saturate((px.y - _BandBottom) / max(1.0, _BandTop - _BandBottom));
                float n = fbm(px / _ScreenParams.y * _NoiseScale);
                // Снизу вверх, с рваным краем из шума.
                float field = lerp(y01, n, _NoiseAmount);

                float frontIn = _Reveal * (1.0 + _Edge);
                float shownIn = 1.0 - smoothstep(frontIn - _Edge, frontIn, field);
                float frontOut = _Erase * (1.0 + _Edge);
                float shownOut = smoothstep(frontOut - _Edge, frontOut, field);

                col.a *= shownIn * shownOut;
                return col;
            }
            ENDCG
        }
    }
}

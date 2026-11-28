#ifndef SHADOWTAN_AUTUMN_BAMBOO_CULM_INCLUDED
#define SHADOWTAN_AUTUMN_BAMBOO_CULM_INCLUDED
#include "AutumnWind.hlsl"

// Procedural culm surface for the baked forest meshes (AutumnDenseForest.AddCulm UV layout):
// u = (atlas column + around) / 8, v = internodes from the root (node ring at frac(v) = 0.17).
// The meshes carry no tangents, so relief is applied with a screen-space surface gradient.

#define AUTUMN_CULM_NODE 0.17

float AutumnCulmHash(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

float AutumnCulmNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3 - 2 * f);
    float a = AutumnCulmHash(i), b = AutumnCulmHash(i + float2(1, 0));
    float c = AutumnCulmHash(i + float2(0, 1)), d = AutumnCulmHash(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float AutumnCulmFbm(float2 p)
{
    return AutumnCulmNoise(p) * 0.55 + AutumnCulmNoise(p * 2.07 + 17.3) * 0.3 + AutumnCulmNoise(p * 4.13 + 41.7) * 0.15;
}

// Smooth band around x = 0 with half-width w, antialiased by the pixel footprint fw.
float AutumnCulmBand(float x, float w, float fw)
{
    float width = w + fw;
    return saturate(1 - abs(x) / width) * (w / width);
}

void AutumnCulmSurface_float(float2 UV, UnityTexture2D BaseMap, float4 Tint, float4 EmissiveTint,
    float3 PositionWS, float3 NormalWS, out float3 BaseColor, out float Smoothness, out float3 NormalOut)
{
    float3 albedo = SAMPLE_TEXTURE2D(BaseMap.tex, BaseMap.samplerstate, BaseMap.GetTransformedUV(UV)).rgb * Tint.rgb;
    float column = floor(UV.x * 8);
    float around = frac(UV.x * 8);
    float v = UV.y;
    float internode = floor(v);
    float d = frac(v) - AUTUMN_CULM_NODE; // signed distance to the node ring, in internodes
    d -= step(0.5, d);                    // the ring belongs to the nearer node
    float height = PositionWS.y;
    float fw = max(fwidth(v), 1e-4);
    // Roughly isotropic surface coordinates in metres: circumference ~0.3 m, internode ~0.52 m.
    float2 surf = float2(around * 0.3, v * 0.52);
    float detail = 1 - smoothstep(0.03, 0.18, fw); // fade sub-centimetre detail with distance

    float hInt = AutumnCulmHash(float2(internode, column * 13.7 + 3.1));
    float hInt2 = AutumnCulmHash(float2(internode * 1.37 + 9.2, column + 61.3));
    float stem = AutumnCulmNoise(PositionWS.xz * 0.9 + column * 4.1);

    // Per-internode tone: brightness, olive remnants and warm sun-dried sections alternate.
    float3 color = albedo * lerp(0.82, 1.16, hInt);
    float lum = dot(color, float3(0.299, 0.587, 0.114));
    float3 olive = lum * float3(0.86, 0.95, 0.62) * 1.05;
    float3 warm = lum * float3(1.22, 0.92, 0.62);
    color = lerp(color, olive, saturate((hInt2 - 0.72) * 2.4) * lerp(0.2, 0.55, stem) * saturate(1.2 - height / 9));
    color = lerp(color, warm, saturate((0.28 - hInt2) * 2.6) * 0.45);
    // Sun-bleached, slightly desaturated upper culm.
    float bleach = smoothstep(4, 12, height) * 0.35;
    color = lerp(color, lerp(float3(lum, lum, lum), float3(0.62, 0.52, 0.36), 0.5) * 1.2, bleach);
    // Gradual darkening inside each internode towards the node above (sap line) for rhythm.
    color *= lerp(1.04, 0.92, smoothstep(0.05, 0.48, d + 0.5) * 0.6);

    // Longitudinal fibres and elongated streaks.
    float fibres = sin(around * 6.2832 * 23 + AutumnCulmNoise(float2(around * 40, v * 3)) * 3) * 0.5 + 0.5;
    float streaks = AutumnCulmFbm(float2(around * 55, v * 1.6 + column * 7));
    color *= lerp(1, lerp(0.95, 1.04, fibres) * lerp(0.9, 1.08, streaks), detail);

    // Water streaks running down from each node.
    float below = saturate(-d / 0.32) * step(d, 0);
    float drip = smoothstep(0.55, 0.85, AutumnCulmNoise(float2(around * 26 + internode * 3.7, v * 0.6)));
    color *= 1 - drip * (1 - below) * step(d, 0) * 0.22 * smoothstep(0, 0.04, -d);

    // Speckles and lichen blotches, mostly on the lower culm.
    float lowMask = 1 - smoothstep(1.5, 6, height);
    float speck = smoothstep(0.84, 0.9, AutumnCulmNoise(surf * 75 + column * 9.1)) * step(0.45, hInt2);
    color = lerp(color, color * 0.55, speck * detail * 0.6);
    float lichenN = AutumnCulmFbm(surf * 18 + float2(column * 3.3, 11.1));
    float lichen = smoothstep(0.7, 0.78, lichenN + lowMask * 0.1 * stem) * (0.05 + 0.95 * lowMask) * step(0.35, stem);
    float3 lichenColor = lerp(float3(0.34, 0.33, 0.27), float3(0.24, 0.26, 0.17), AutumnCulmNoise(surf * 40));
    color = lerp(color, lerp(color, lichenColor, 0.5), lichen * 0.7);
    // Moss and soil at the base.
    float moss = (1 - smoothstep(0.25, 1.1 + stem * 0.8, height)) * smoothstep(0.45, 0.75, AutumnCulmFbm(surf * 9 + 5));
    color = lerp(color, float3(0.11, 0.115, 0.05), moss * 0.8);
    float soil = 1 - smoothstep(0.08, 0.32 + AutumnCulmNoise(surf * 14) * 0.25, height);
    color *= lerp(1, 0.42, soil);

    // Papery culm sheath remnants hanging from the lower nodes, with a ragged upper edge.
    float sheathOn = step(0.7, hInt2) * (1 - smoothstep(1.4, 3.2, height));
    float sheathTop = lerp(0.18, 0.62, hInt) * (0.8 + 0.35 * AutumnCulmFbm(float2(around * 18, internode)));
    float sheath = sheathOn * step(0, d) * (1 - smoothstep(sheathTop - 0.015 - fw, sheathTop, d));
    float3 sheathColor = lerp(float3(0.34, 0.26, 0.17), float3(0.24, 0.17, 0.11), AutumnCulmFbm(float2(around * 90, v * 4)));
    color = lerp(color, sheathColor, sheath);

    // Node: dark scar line, slightly swollen supranodal ridge, pale waxy bloom just below it.
    float scar = AutumnCulmBand(d, 0.006, fw);
    float ridge = AutumnCulmBand(d - 0.022, 0.018, fw);
    float swell = AutumnCulmBand(d, 0.07, fw);
    float bloom = smoothstep(-0.085, -0.035, d) * (1 - smoothstep(-0.02, -0.006, d)) * (1 - sheath);
    color = lerp(color, color * 0.35, scar);
    color = lerp(color, lerp(color, float3(0.62, 0.6, 0.53), 0.45), bloom * lerp(0.1, 0.6, hInt2) * (1 - soil));
    color *= 1 + ridge * 0.12;

    // Waxy internodes are glossy; bloom, lichen, sheath, dirt and scars are matte.
    float gloss = lerp(0.36, 0.52, hInt) * lerp(1, 0.75, bleach * 2.5);
    gloss = lerp(gloss, 0.12, saturate(lichen + moss + soil + sheath));
    gloss = lerp(gloss, 0.1, bloom);
    gloss = lerp(gloss, 0.22, scar);
    gloss *= lerp(1, lerp(0.85, 1.05, streaks), detail);
    Smoothness = gloss;
    BaseColor = saturate(color);

    // Relief in metres: node ridge and swelling, fibres, sheath edge and lichen crust.
    float relief = ridge * 0.0035 + swell * 0.0025 - scar * 0.0012;
    relief += (fibres - 0.5) * 0.00035 * detail + sheath * 0.0008 + lichen * 0.0006 * detail;
    float3 n = normalize(NormalWS);
#if defined(SHADER_STAGE_RAY_TRACING)
    NormalOut = n;
#else
    // Mikkelsen 2010, "Bump Mapping Unparametrized Surfaces on the GPU".
    float3 dpdx = ddx(PositionWS), dpdy = ddy(PositionWS);
    float3 r1 = cross(dpdy, n), r2 = cross(n, dpdx);
    float det = dot(dpdx, r1);
    float3 gradient = sign(det) * (ddx(relief) * r1 + ddy(relief) * r2);
    float3 bumped = abs(det) * n - gradient;
    NormalOut = dot(bumped, bumped) > 1e-20 ? normalize(bumped) : n;
#endif
}
#endif

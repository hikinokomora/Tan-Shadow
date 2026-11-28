#ifndef SHADOWTAN_GPU_GRASS_INCLUDED
#define SHADOWTAN_GPU_GRASS_INCLUDED
#include "AutumnWind.hlsl"

// Must match AutumnGpuGrass.TrailSize.
#define AUTUMN_GRASS_TRAIL 24
// Pushers only exist near the player camera; farther tufts skip the trail loop.
#define AUTUMN_GRASS_TRAIL_RANGE 40

float4 _AutumnGrassObserver;
// xyz: absolute world position of a pusher sample, w: push radius (m).
float4 _AutumnGrassPushers[AUTUMN_GRASS_TRAIL];
// xy: horizontal travel direction, z: strength (1 = under the actor, decays and springs back over time).
float4 _AutumnGrassPusherForces[AUTUMN_GRASS_TRAIL];

float AutumnGrassHash(float2 p)
{
    return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);
}

// Rodrigues rotation around a unit axis.
float3 AutumnGrassRotate(float3 v, float3 axis, float angle)
{
    float s = sin(angle), c = cos(angle);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1 - c);
}

// UV.x: blade id + across-blade coordinate, UV.y: root-to-tip, UV.zw: blade root (object XZ).
void AutumnGpuBlade_float(float3 PositionOS, float4 UV, float Time, out float3 BentPositionOS)
{
    float3 tuftWS = GetAbsolutePositionWS(TransformObjectToWorld(float3(0, 0, 0)));
    float id = floor(UV.x);
    float t = saturate(UV.y);
    float phase = AutumnGrassHash(tuftWS.xz);
    // Only a minority of tufts carry pale seed heads. Keep the blade silhouettes varied.
    if (id >= 15 && phase < 0.62)
    {
        BentPositionOS = float3(0, 0, 0);
        return;
    }

    float3 bladeOS = float3(UV.z, 0, UV.w);
    float spread = lerp(0.88, 1.2, phase);
    PositionOS.xz *= spread;
    bladeOS.xz *= spread;
    PositionOS.y *= lerp(0.92, 1.08, phase);
    if (id < 15)
        PositionOS.y *= lerp(0.84, 1.1, frac(phase * 7.13 + id * 0.37));

    float visibility = 1 - smoothstep(max(1, _AutumnGrassObserver.w - 18),
        max(2, _AutumnGrassObserver.w), length(tuftWS - _AutumnGrassObserver.xyz));
    PositionOS *= visibility;
    bladeOS *= visibility;

    float3 bladeWS = GetAbsolutePositionWS(TransformObjectToWorld(bladeOS));
    float bladePhase = AutumnGrassHash(bladeWS.xz * 7.31 + id * 1.618);
    float height = length(TransformObjectToWorldDir(float3(0, 1, 0), false));
    float mask = pow(t, 1.7); // stiff base, supple tip

    // Wind: a travelling gust leans the whole tuft downwind; every blade also sways on its own
    // frequency and its tip flutters, so neighbours never move in lockstep.
    float clock = lerp(Time, _AutumnWindEditorClock.x, _AutumnWindEditorClock.y);
    float wave = AutumnWindWave(tuftWS.xz, phase * 1.8, Time, 0.85);
    float gust = sin(dot(tuftWS.xz, float2(0.17, 0.11)) - clock * 1.6);
    float3 windDir = _AutumnWindDirection.xyz;
    float3 crossWind = float3(-windDir.z, 0, windDir.x);
    float amplitude = height * (0.10 + 0.22 * _AutumnWindStrength) * visibility;
    float lean = 0.3 + 0.7 * wave + 0.3 * gust * _AutumnWindGust;
    float sway = sin(clock * (1.6 + bladePhase * 1.4) + bladePhase * 6.2832);
    float flutter = sin(clock * (5.2 + bladePhase * 3.1) + t * 4 + bladePhase * 19);
    float3 wind = windDir * lean * amplitude * mask;
    wind += (windDir * 0.35 + crossWind * (bladePhase - 0.5) * 1.6) * sway * amplitude * 0.38 * mask;
    wind += crossWind * flutter * (0.018 + 0.02 * _AutumnWindStrength) * t * t * t * height * visibility;

    // Pushers (heroine, tiger) and their fading trail: each blade lays down along the travel
    // direction around its own root, then springs back as the sample's strength decays.
    float2 trample = 0;
    [branch] if (length(tuftWS - _AutumnGrassObserver.xyz) < AUTUMN_GRASS_TRAIL_RANGE)
    [loop] for (int i = 0; i < AUTUMN_GRASS_TRAIL; i++)
    {
        float4 pusher = _AutumnGrassPushers[i];
        float4 force = _AutumnGrassPusherForces[i];
        float2 delta = bladeWS.xz - pusher.xz;
        float range = length(delta);
        float radius = max(pusher.w, 0.001);
        float k = (1 - smoothstep(radius * 0.2, radius, range)) *
                  (1 - smoothstep(0.7, 2.8, abs(bladeWS.y - pusher.y))) * force.z;
        float2 radial = delta / max(range, 0.02);
        trample += normalize(radial + force.xy * 0.9 + 1e-4) * k;
    }
    float amount = length(trample);
    float bend = clamp(amount, -0.35, 1) * visibility;
    float3 local = TransformObjectToWorldDir(PositionOS - bladeOS, false);
    float3 laid = local;
    if (abs(bend) > 0.001)
    {
        float2 dir = trample / max(amount, 1e-4);
        float3 axis = normalize(cross(float3(0, 1, 0), float3(dir.x, 0, dir.y)));
        laid = AutumnGrassRotate(local, axis, bend * 1.35 * (0.45 + 0.55 * t));
    }
    // Flattened grass is pinned under the body and barely catches the wind.
    wind *= 1 - saturate(bend) * 0.75;
    // Approximate arc length preservation keeps strong gusts from stretching the tips.
    wind.y -= min(dot(wind.xz, wind.xz) / max(2 * height, 0.1), height * 0.22) * t;

    BentPositionOS = PositionOS + TransformWorldToObjectDir(laid - local + wind, false);
    BentPositionOS = AutumnBambooImpulse(BentPositionOS, tuftWS.xz, mask * 0.65);
}

void AutumnGpuSurface_float(float4 UV, UnityTexture2D BaseMap, float4 Tint, float4 EmissiveTint,
    out float3 BaseColor, out float Alpha, out float3 Emission)
{
    float t = saturate(UV.y);
    float seed = floor(UV.x);
    float variation = AutumnGrassHash(float2(seed * 7.31, 2.3) + UV.zw * 37);
    float variation2 = AutumnGrassHash(UV.zw * 91 + seed);
    // Linear-space autumn palette: deep roots, warm dry blades, pale silver seed heads.
    float3 root = float3(0.028, 0.017, 0.009);
    float3 body = lerp(float3(0.17, 0.088, 0.038), float3(0.32, 0.235, 0.105), variation);
    // A few blades keep a trace of summer olive or are already bleached.
    body = lerp(body, float3(0.16, 0.15, 0.06), step(0.88, variation2) * 0.7);
    body = lerp(body, float3(0.42, 0.35, 0.22), step(variation2, 0.07) * 0.8);
    float3 tip = lerp(float3(0.45, 0.36, 0.22), float3(0.55, 0.47, 0.32), variation2);
    float3 grass = lerp(root, body, smoothstep(0, 0.42, t));
    grass = lerp(grass, tip, smoothstep(0.62, 1, t) * 0.7);
    // Midrib and fine longitudinal veins.
    float across = frac(UV.x);
    float rib = pow(saturate(1 - abs(across * 2 - 1)), 8);
    float veins = 0.5 + 0.5 * sin(across * 40 + variation * 6);
    grass *= lerp(0.84, 1.12, rib) * lerp(0.94, 1.03, veins);
    // Dry, darker blotches along some blades.
    float blotch = smoothstep(0.62, 0.9, AutumnGrassHash(float2(floor(t * 9), seed + variation * 13)));
    grass *= 1 - blotch * 0.22 * step(0.5, variation);
    float plume = step(16, seed);
    grass = lerp(grass, lerp(float3(0.28, 0.21, 0.12), float3(0.67, 0.59, 0.43), t), plume);
    BaseColor = grass * Tint.rgb;
    Alpha = 1;
    Emission = 0; // HDRP lighting and colored transmission, never yellow self-illumination.
}
#endif

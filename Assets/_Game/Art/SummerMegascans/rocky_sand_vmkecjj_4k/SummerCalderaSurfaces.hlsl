
#ifndef SUMMER_CALDERA_SURFACES_INCLUDED
#define SUMMER_CALDERA_SURFACES_INCLUDED

TEXTURE2D(_FloorColorMap);
SAMPLER(sampler_FloorColorMap);
TEXTURE2D(_FloorNormalMap);
SAMPLER(sampler_FloorNormalMap);
TEXTURE2D(_FloorMaskMap);
SAMPLER(sampler_FloorMaskMap);
TEXTURE2D(_CliffColorMap);
SAMPLER(sampler_CliffColorMap);
TEXTURE2D(_CliffNormalMap);
SAMPLER(sampler_CliffNormalMap);
TEXTURE2D(_CliffMaskMap);
SAMPLER(sampler_CliffMaskMap);
float4 _FloorColorMap_ST, _CliffColorMap_ST;
float4 _FloorTint, _CliffTint;
float _FloorNormalScale, _CliffNormalScale, _CliffRelief, _CalderaSurfaces;

#define _BaseColorMap _FloorColorMap
#define _NormalMap _FloorNormalMap
#define _MaskMap _FloorMaskMap
#define _NormalScale _FloorNormalScale
#define sampler_BaseColorMap sampler_FloorColorMap
#define sampler_NormalMap sampler_FloorNormalMap
#define sampler_MaskMap sampler_FloorMaskMap
void SummerSampleFloorTile(float2 uv, float2 dx, float2 dy, float2 cell,
                        out float3 albedo, out float2 gradient, out float2 aoSmoothness)
{
    const float3 variation = QinglongTileHash(cell);
    float sine, cosine;
    sincos(variation.z * TWO_PI, sine, cosine);
    const float scale = lerp(0.88, 1.12, variation.y);
    const float2x2 rotation = float2x2(cosine, -sine, sine, cosine);
    const float2 tileUV = mul(rotation, uv - cell) * scale + variation.xy;

    #if defined(SHADER_STAGE_RAY_TRACING)
        #define QINGLONG_SAMPLE(map) SAMPLE_TEXTURE2D_LOD(map, sampler##map, tileUV, 0)
    #else
        const float2 tileDx = mul(rotation, dx) * scale;
        const float2 tileDy = mul(rotation, dy) * scale;
        #define QINGLONG_SAMPLE(map) SAMPLE_TEXTURE2D_GRAD(map, sampler##map, tileUV, tileDx, tileDy)
    #endif
    albedo = QINGLONG_SAMPLE(_BaseColorMap).rgb;
    const float3 normal = UnpackNormalScale(QINGLONG_SAMPLE(_NormalMap), _NormalScale);
    gradient = mul(transpose(rotation), -normal.xy / max(normal.z, 0.25));
    aoSmoothness = QINGLONG_SAMPLE(_MaskMap).ga;
    #undef QINGLONG_SAMPLE
}
#undef _BaseColorMap
#undef _NormalMap
#undef _MaskMap
#undef _NormalScale
#undef sampler_BaseColorMap
#undef sampler_NormalMap
#undef sampler_MaskMap

void SummerSampleFloor(float2 uv, float2 dx, float2 dy, out float3 color, out float3 gradient, out float2 materialMask)
{
    // Split a regular grid into equilateral triangles. Across each edge, the two
    // shared vertices retain their samples while the third one's weight reaches zero.
    const float3 variation = QinglongGroundNoise(uv * 0.21);
    const float2 grid = mul(float2x2(1.0, -0.57735027, 0.0, 1.15470054), uv * 0.64) + (variation.xy - 0.5) * 0.72;
    const float2 cell = floor(grid);
    const float2 f = frac(grid);
    const float lastWeight = 1.0 - f.x - f.y;
    const bool upper = lastWeight < 0.0;
    float3 weights = upper ? float3(1.0 - f.y, 1.0 - f.x, -lastWeight) : float3(f.x, f.y, lastWeight);
    weights = weights * weights;
    weights /= dot(weights, float3(1, 1, 1));

    float3 a, b, c;
    float2 ga, gb, gc, ma, mb, mc;
    SummerSampleFloorTile(uv, dx, dy, cell + float2(1, 0), a, ga, ma);
    SummerSampleFloorTile(uv, dx, dy, cell + float2(0, 1), b, gb, mb);
    SummerSampleFloorTile(uv, dx, dy, cell + (upper ? 1.0 : 0.0), c, gc, mc);
    color = (a * weights.x + b * weights.y + c * weights.z) * lerp(.87, 1.12, variation.z);
    float2 slopes = ga * weights.x + gb * weights.y + gc * weights.z;
    gradient = float3(slopes.x, 0, slopes.y);
    materialMask = ma * weights.x + mb * weights.y + mc * weights.z;
}

#if defined(SHADER_STAGE_RAY_TRACING)
#define SUMMER_CLIFF_SAMPLE(tex, uv, dx, dy) SAMPLE_TEXTURE2D_LOD(tex, sampler##tex, uv, 0)
#else
#define SUMMER_CLIFF_SAMPLE(tex, uv, dx, dy) SAMPLE_TEXTURE2D_GRAD(tex, sampler##tex, uv, dx, dy)
#endif

float SummerCliffHeight(float3 p, float3 weights, float3 dx, float3 dy)
{
    return weights.x * SUMMER_CLIFF_SAMPLE(_CliffMaskMap, p.zy, dx.zy, dy.zy).b
         + weights.y * SUMMER_CLIFF_SAMPLE(_CliffMaskMap, p.xz, dx.xz, dy.xz).b
         + weights.z * SUMMER_CLIFF_SAMPLE(_CliffMaskMap, p.xy, dx.xy, dy.xy).b;
}

float3 SummerCliffParallax(float3 p, float3 weights, float3 dx, float3 dy, float3 n, float3 v, float strength)
{
    float viewDot = max(dot(n, v), .20);
    float3 span = (v / viewDot - n) * strength;
    const float stepDepth = .1;
    float3 previous = p;
    float previousError = 1.0 - SummerCliffHeight(p, weights, dx, dy);
    UNITY_LOOP for (int i = 1; i <= 10; ++i)
    {
        float depth = i * stepDepth;
        float3 next = p - span * depth;
        float error = 1.0 - SummerCliffHeight(next, weights, dx, dy) - depth;
        if (error <= 0.0)
            return lerp(next, previous, saturate(-error / max(previousError - error, .0001)));
        previous = next;
        previousError = error;
    }
    return previous;
}

void SummerSampleCliff(float3 p, float3 dx, float3 dy, float3 n, float3 view, float distance,
    out float3 color, out float3 gradient, out float2 materialMask)
{
    float3 weights = pow(abs(n), 4.0);
    weights /= max(dot(weights, float3(1,1,1)), .0001);
    float relief = _CliffRelief * (1.0 - smoothstep(38.0, 100.0, distance));
#if !defined(SHADER_STAGE_RAY_TRACING)
    UNITY_BRANCH if (relief > .0001)
        p = SummerCliffParallax(p, weights, dx, dy, n, view, relief);
#endif
    color = weights.x * SUMMER_CLIFF_SAMPLE(_CliffColorMap, p.zy, dx.zy, dy.zy).rgb
          + weights.y * SUMMER_CLIFF_SAMPLE(_CliffColorMap, p.xz, dx.xz, dy.xz).rgb
          + weights.z * SUMMER_CLIFF_SAMPLE(_CliffColorMap, p.xy, dx.xy, dy.xy).rgb;
    materialMask = weights.x * SUMMER_CLIFF_SAMPLE(_CliffMaskMap, p.zy, dx.zy, dy.zy).ga
                 + weights.y * SUMMER_CLIFF_SAMPLE(_CliffMaskMap, p.xz, dx.xz, dy.xz).ga
                 + weights.z * SUMMER_CLIFF_SAMPLE(_CliffMaskMap, p.xy, dx.xy, dy.xy).ga;
    float3 a = UnpackNormalScale(SUMMER_CLIFF_SAMPLE(_CliffNormalMap, p.zy, dx.zy, dy.zy), _CliffNormalScale);
    float3 b = UnpackNormalScale(SUMMER_CLIFF_SAMPLE(_CliffNormalMap, p.xz, dx.xz, dy.xz), _CliffNormalScale);
    float3 c = UnpackNormalScale(SUMMER_CLIFF_SAMPLE(_CliffNormalMap, p.xy, dx.xy, dy.xy), _CliffNormalScale);
    gradient = -weights.x * float3(0,a.y,a.x) / max(a.z, .30)
               -weights.y * float3(b.x,0,b.y) / max(b.z, .30)
               -weights.z * float3(c.x,c.y,0) / max(c.z, .30);
}

void SummerApplyCaldera(FragInputs input, float3 view, inout SurfaceData surface,
    inout float3 normalTS, inout float blend)
{
    UNITY_BRANCH if (_CalderaSurfaces > .5)
    {
        float3 world = GetAbsolutePositionWS(input.positionRWS);
        float3 normal = normalize(input.tangentToWorld[2]);
        float radius = length(world.xz - _SandRim.xy);
        // The volcano ends where the central elevation gives way to the arena.
        float cliff = (1.0 - smoothstep(85.0, 94.0, radius)) * smoothstep(.32, 1.55, world.y);
        float edgeNoise = (QinglongGroundNoise(world.xz * .47).z - .5) * .48;
        float floorWeight = smoothstep(56.0, 65.0, radius) * (1.0 - smoothstep(114.0, 124.0, radius))
            * (1.0 - smoothstep(.31, 1.32, world.y + edgeNoise)) * smoothstep(.86, .967, normal.y);
        floorWeight *= (1.0 - cliff) * (1.0 - blend);

        float2 floorUV = world.xz * _FloorColorMap_ST.xy + _FloorColorMap_ST.zw;
        float3 cliffUV = world * _CliffColorMap_ST.x + _CliffColorMap_ST.z;
#if defined(SHADER_STAGE_RAY_TRACING)
        float3 dx = 0.0, dy = 0.0;
        float2 floorDx = 0.0, floorDy = 0.0;
#else
        float3 dx = ddx(cliffUV), dy = ddy(cliffUV);
        float2 floorDx = ddx(floorUV), floorDy = ddy(floorUV);
#endif
        float3 gradient = 0.0;
        float added = 0.0;
        UNITY_BRANCH if (floorWeight > .0001)
        {
            float3 color, slope;
            float2 mask;
            SummerSampleFloor(floorUV, floorDx, floorDy, color, slope, mask);
            surface.baseColor = lerp(surface.baseColor, color * _FloorTint.rgb, floorWeight);
            surface.ambientOcclusion = lerp(surface.ambientOcclusion, lerp(.66, 1.0, mask.x), floorWeight);
            surface.perceptualSmoothness = lerp(surface.perceptualSmoothness, lerp(.12, .48, mask.y), floorWeight);
            surface.metallic = lerp(surface.metallic, 0.0, floorWeight);
            gradient = slope * floorWeight;
            added = floorWeight;
        }
        UNITY_BRANCH if (cliff > .0001)
        {
            float3 color, slope;
            float2 mask;
            SummerSampleCliff(cliffUV, dx, dy, normal, view, length(input.positionRWS), color, slope, mask);
            surface.baseColor = lerp(surface.baseColor, color * _CliffTint.rgb, cliff);
            surface.ambientOcclusion = lerp(surface.ambientOcclusion, lerp(.52, 1.0, mask.x), cliff);
            surface.perceptualSmoothness = lerp(surface.perceptualSmoothness, lerp(.13, .49, mask.y), cliff);
            surface.metallic = lerp(surface.metallic, 0.0, cliff);
            gradient = gradient * (1.0 - cliff) + slope * cliff;
            added = added * (1.0 - cliff) + cliff;
        }
        if (added > .0001)
        {
            float3 worldGradient = (gradient - normal * dot(normal, gradient)) / added;
#if defined(SURFACE_GRADIENT)
            float3 detail = worldGradient;
#else
            float3 detail = TransformWorldToTangent(normalize(normal - worldGradient), input.tangentToWorld);
#endif
            float total = added + blend * (1.0 - added);
            normalTS = (normalTS * blend * (1.0 - added) + detail * added) / max(total, .0001);
            blend = total;
        }
    }
}
#undef SUMMER_CLIFF_SAMPLE
#endif

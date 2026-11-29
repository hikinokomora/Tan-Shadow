
#ifndef SUMMER_RIM_SAND_SURFACE_INCLUDED
#define SUMMER_RIM_SAND_SURFACE_INCLUDED

TEXTURE2D(_SandColorMap);
SAMPLER(sampler_SandColorMap);
TEXTURE2D(_SandNormalMap);
SAMPLER(sampler_SandNormalMap);
TEXTURE2D(_SandMaskMap);
SAMPLER(sampler_SandMaskMap);
float4 _SandColorMap_ST;
float4 _SandTint;
float4 _SandRim;
float4 _SandRimHeights;
float _SandNormalScale;

// The three shared corners, rotations, offsets and matching map derivatives
// are adapted from the project's QinglongSurface ground shader.
#define _BaseColorMap _SandColorMap
#define _NormalMap _SandNormalMap
#define _MaskMap _SandMaskMap
#define _NormalScale _SandNormalScale
#define sampler_BaseColorMap sampler_SandColorMap
#define sampler_NormalMap sampler_SandNormalMap
#define sampler_MaskMap sampler_SandMaskMap
float3 QinglongTileHash(float2 cell)
{
    float3 hash = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
    hash += dot(hash, hash.yxz + 33.33);
    return frac((hash.xxy + hash.yzz) * hash.zyx);
}

float3 QinglongGroundNoise(float2 position)
{
    const float2 cell = floor(position);
    float2 blend = frac(position);
    blend = blend * blend * (3.0 - 2.0 * blend);
    return lerp(lerp(QinglongTileHash(cell), QinglongTileHash(cell + float2(1, 0)), blend.x),
                lerp(QinglongTileHash(cell + float2(0, 1)), QinglongTileHash(cell + 1.0), blend.x), blend.y);
}

// Use the same rotated coordinates for all three maps so their details stay aligned.
void QinglongSampleTile(float2 uv, float2 dx, float2 dy, float2 cell,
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

float SummerApplyRimSand(FragInputs input, inout SurfaceData surface, inout float3 sandNormal)
{
    sandNormal = 0.0;
    const float3 world = GetAbsolutePositionWS(input.positionRWS);
    const float radial = length(world.xz - _SandRim.xy);
    const float transition = smoothstep(_SandRim.z, _SandRim.w, radial)
        * smoothstep(_SandRimHeights.x, _SandRimHeights.y, world.y);
    const float2 uv = world.xz * _SandColorMap_ST.xy + _SandColorMap_ST.zw;
    #if defined(SHADER_STAGE_RAY_TRACING)
        const float2 dx = 0.0;
        const float2 dy = 0.0;
    #else
        const float2 dx = ddx(uv);
        const float2 dy = ddy(uv);
    #endif

    UNITY_BRANCH if (transition >= 0.0001)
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
        QinglongSampleTile(uv, dx, dy, cell + float2(1, 0), a, ga, ma);
        QinglongSampleTile(uv, dx, dy, cell + float2(0, 1), b, gb, mb);
        QinglongSampleTile(uv, dx, dy, cell + (upper ? 1.0 : 0.0), c, gc, mc);

        float2 gradient = ga * weights.x + gb * weights.y + gc * weights.z;
        const float2 mask = ma * weights.x + mb * weights.y + mc * weights.z;
        const float3 normal = normalize(input.tangentToWorld[2]);
        const float3 volumeGradient = float3(gradient.x, 0.0, gradient.y);
        const float3 worldGradient = volumeGradient - normal * dot(normal, volumeGradient);
    #if defined(SURFACE_GRADIENT)
        sandNormal = worldGradient;
    #else
        sandNormal = TransformWorldToTangent(normalize(normal - worldGradient), input.tangentToWorld);
    #endif
        surface.baseColor = lerp(surface.baseColor, (a * weights.x + b * weights.y + c * weights.z)
            * _SandTint.rgb * lerp(0.86, 1.13, variation.z), transition);
        surface.metallic = lerp(surface.metallic, 0.0, transition);
        surface.ambientOcclusion = lerp(surface.ambientOcclusion, lerp(0.68, 1.0, mask.x), transition);
        surface.perceptualSmoothness = lerp(surface.perceptualSmoothness, lerp(0.10, 0.49, mask.y), transition);
    }
    return transition;
}

#endif

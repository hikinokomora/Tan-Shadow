#ifndef TAN_SHADOW_SPRING_ENVIRONMENT_STYLE
#define TAN_SHADOW_SPRING_ENVIRONMENT_STYLE

// Palette extraction shared with the HDRP Shader Graph used on scan materials.
float4 _SpringStyleShape;   // amount, surface detail, contrast, exposure
float4 _SpringStyleTones;   // levels, edge softness, shadow lift, matte finish
float4 _SpringStyleHueA;    // red, orange, yellow, green
float4 _SpringStyleHueB;    // cyan, blue, violet, magenta
float4 _SpringStyleFlags;   // enabled, global saturation
float4 _SpringStyleDefinition; // bands, crisp texture, creases, cel contrast
float4 _SpringStyleShadowTint;
float4 _SpringStyleLightTint;

float SpringStyleStrength() { return saturate(_SpringStyleShape.x) * _SpringStyleFlags.x; }

float SpringStyleLuma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

float SpringHueSaturation(float h)
{
    if (h < 120.0)
    {
        if (h < 30.0) return lerp(_SpringStyleHueA.x, _SpringStyleHueA.y, h / 30.0);
        if (h < 60.0) return lerp(_SpringStyleHueA.y, _SpringStyleHueA.z, (h - 30.0) / 30.0);
        return lerp(_SpringStyleHueA.z, _SpringStyleHueA.w, (h - 60.0) / 60.0);
    }
    if (h < 240.0)
    {
        if (h < 180.0) return lerp(_SpringStyleHueA.w, _SpringStyleHueB.x, (h - 120.0) / 60.0);
        return lerp(_SpringStyleHueB.x, _SpringStyleHueB.y, (h - 180.0) / 60.0);
    }
    if (h < 280.0) return lerp(_SpringStyleHueB.y, _SpringStyleHueB.z, (h - 240.0) / 40.0);
    if (h < 320.0) return lerp(_SpringStyleHueB.z, _SpringStyleHueB.w, (h - 280.0) / 40.0);
    return lerp(_SpringStyleHueB.w, _SpringStyleHueA.x, (h - 320.0) / 40.0);
}

float3 SpringGradeSaturation(float3 source)
{
    if (_SpringStyleFlags.x < 0.5) return source;

    // Hue ranges follow perceptual RGB so the Inspector names match the visible colors.
    float3 rgb = sqrt(max(0.0, source));
    float high = max(rgb.r, max(rgb.g, rgb.b));
    float low = min(rgb.r, min(rgb.g, rgb.b));
    float chroma = high - low;
    float d = max(chroma, 0.0001);
    float h = high == rgb.r ? (rgb.g - rgb.b) / d :
              high == rgb.g ? 2.0 + (rgb.b - rgb.r) / d : 4.0 + (rgb.r - rgb.g) / d;
    h = frac(h / 6.0) * 360.0;
    float luma = SpringStyleLuma(rgb);
    float sat = lerp(1.0, SpringHueSaturation(h), smoothstep(0.01, 0.09, chroma)) * _SpringStyleFlags.y;
    rgb = max(0.0, luma + (rgb - luma) * sat);

    return rgb * rgb;
}

float3 SpringStyleColor(float3 source)
{
    if (SpringStyleStrength() <= 0.0) return source;
    float3 rgb = sqrt(max(0.0, source));
    float luma = SpringStyleLuma(rgb);

    float tone = max(0.0, (luma - 0.48) * _SpringStyleShape.z + 0.48);
    tone = tone * exp2(_SpringStyleShape.w) + _SpringStyleTones.z * (1.0 - saturate(tone));
    float levels = max(2.0, _SpringStyleTones.x) - 1.0;
    float scaled = saturate(tone) * levels;
    float shoulder = lerp(0.025, 0.5, _SpringStyleTones.y);
    float band = (floor(scaled) + smoothstep(0.5 - shoulder, 0.5 + shoulder, frac(scaled))) / levels;
    float shaped = lerp(tone, band, _SpringStyleDefinition.x);
    rgb *= lerp(1.0, shaped / max(luma, 0.025), SpringStyleStrength());
    float3 tint = lerp(_SpringStyleShadowTint.rgb, _SpringStyleLightTint.rgb, smoothstep(0.23, 0.77, luma));
    return max(0.0, rgb * rgb * lerp(1.0, tint, SpringStyleStrength()));
}

float3 SpringStyleCreases(float3 color, float ambientOcclusion)
{
    float crease = 1.0 - smoothstep(0.28, 0.83, ambientOcclusion);
    return color * (1.0 - crease * _SpringStyleDefinition.z * SpringStyleStrength() * 0.48);
}

#endif

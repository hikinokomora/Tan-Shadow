#ifndef QINGLONG_GRASS_WIND_INCLUDED
#define QINGLONG_GRASS_WIND_INCLUDED

float4 _QinglongGrassActor;
float4 _QinglongGrassActorMotion;
float4 _QinglongGrassView;

void ApplyVertexModification(AttributesMesh input, float3 normalWS, inout float3 positionRWS, float3 timeParameters)
{
    const float3 world = GetAbsolutePositionWS(positionRWS);
    const float height = saturate(input.uv0.x);
    const float flexibility = height * height;
    const float time = timeParameters.x;
    const float broad = sin(dot(world.xz, float2(0.31, 0.23)) - time * 2.65);
    const float ripple = sin(dot(world.xz, float2(-0.46, 0.59)) + time * 4.65 + input.uv0.y);
    const float gust = 0.10 + broad * 0.075 + ripple * 0.030;
    const float2 fromActor = world.xz - _QinglongGrassActor.xz;
    const float2 heading = _QinglongGrassActorMotion.xy;
    const float2 side = float2(heading.y, -heading.x);
    const float lateral = dot(fromActor, side);
    const float longitudinal = dot(fromActor, heading);
    const float influence = (1 - smoothstep(0.34, 0.93, abs(lateral)))
                          * (1 - smoothstep(0.29, 1.10, abs(longitudinal + 0.23)))
                          * (1 - smoothstep(0.65, 1.35, abs(world.y - _QinglongGrassActor.y)))
                          * _QinglongGrassActor.w * _QinglongGrassActorMotion.z;
    const float part = clamp((lateral + (input.uv0.y - 0.5) * 0.055) / 0.13, -1.0, 1.0);
    positionRWS.xz += flexibility * (float2(0.91, 0.42) * gust + side * part * influence * 0.34);
    positionRWS.y -= flexibility * (abs(gust) * 0.12 + influence * 0.095);

    // Sink blades into their own hill before their tile reaches the streaming edge.
    const float range = _QinglongGrassView.w;
    const float rangeFade = smoothstep(range - 10, range, distance(world.xz, _QinglongGrassView.xz));
    positionRWS.y -= rangeFade * 0.86;
}

#endif


#ifndef QINGLONG_FOLIAGE_WIND_INCLUDED
#define QINGLONG_FOLIAGE_WIND_INCLUDED

float4 _QinglongGrassActor;
float4 _QinglongGrassActorMotion;
float4 _QinglongFoliageVisibility;

void ApplyVertexModification(AttributesMesh input, float3 normalWS, inout float3 positionRWS, float3 timeParameters)
{
    const float3 world = GetAbsolutePositionWS(positionRWS);
    const float3 root = GetAbsolutePositionWS(TransformObjectToWorld(float3(0, 0, 0)));
    const bool sharedMesh = _QinglongPlantSettings.w > 0.5;
    const float height = sharedMesh ? input.color.a : input.positionOS.y / max(0.08, _QinglongPlantSettings.y);
    const float flexibility = smoothstep(0.055, 1.15, height);
    const float2 windAnchor = sharedMesh ? world.xz : root.xz;
    const float phase = dot(windAnchor, float2(.47, .31));
    const float t = timeParameters.x;
    const float wave = sin(t * 1.58 + phase) * .72 + sin(t * 2.73 - phase * .62) * .28;
    const float2 wind = float2(.90, .44) * (wave + .24) * _QinglongPlantSettings.x;

    // A small sideward deflection opens a path across the plant, with no bend at the root.
    const float2 heading = _QinglongGrassActorMotion.xy;
    const float2 side = float2(heading.y, -heading.x);
    const float3 localContact = sharedMesh ? world : root;
    const float2 offset = localContact.xz - _QinglongGrassActor.xz;
    const float lateral = dot(offset, side);
    const float along = dot(offset, heading);
    const float nearActor = (1 - smoothstep(.36, 1.14, abs(lateral)))
                          * (1 - smoothstep(.30, 1.17, abs(along + .17)))
                          * (1 - smoothstep(.60, 1.35, abs(localContact.y - _QinglongGrassActor.y)))
                          * _QinglongGrassActor.w * _QinglongGrassActorMotion.z;
    const float2 push = side * clamp(lateral / .20, -1, 1) * nearActor * _QinglongPlantSettings.z;
    positionRWS.xz += flexibility * (wind + push);

    if (!sharedMesh && _QinglongFoliageVisibility.w > 0)
    {
        const float distanceToView = distance(root.xz, _QinglongFoliageVisibility.xy);
        const float growth = 1.0 - smoothstep(_QinglongFoliageVisibility.z, _QinglongFoliageVisibility.w, distanceToView);
        const float3 rootRWS = TransformObjectToWorld(float3(0, 0, 0));
        positionRWS = rootRWS + (positionRWS - rootRWS) * growth;
    }
}

#endif


using UnityEngine;

namespace TanShadow.Summer
{
    public sealed class ZhuqueFireburst : MonoBehaviour
    {
        [SerializeField] ParticleSystem flame;
        [SerializeField] ParticleSystem embers;

        public void Emit(ZhuqueBird bird, Vector3 center)
        {
            Clear();
            Vector3 right = bird.transform.right;
            Vector3 up = Vector3.up;
            Vector3 forward = bird.transform.forward;
            Vector3 tail = bird.TailRoot;
            Vector3 leftWing = bird.GetRecoveryWingPoint(false);
            Vector3 rightWing = bird.GetRecoveryWingPoint(true);

            EmitFlame(center + up * 0.25f, up * 1.4f + forward * 0.4f, 4.9f, 0.66f, -3f);
            EmitFlame(Vector3.Lerp(center, leftWing, 0.7f), -right * 3.5f + up, 3.8f, 0.57f, 25f);
            EmitFlame(Vector3.Lerp(center, rightWing, 0.7f), right * 3.8f + up, 3.9f, 0.61f, -23f);
            EmitFlame(tail - forward * 0.45f + up * 0.15f, -forward * 3.9f + up, 3.7f, 0.64f, 11f);
            EmitFlame(leftWing - right * 0.40f + up * 0.28f - forward * 0.25f, -right * 5.2f + up * 2f, 4.05f, 0.68f, -33f);
            EmitFlame(rightWing + right * 0.48f + up * 0.24f - forward * 0.40f, right * 4.9f + up * 1.8f, 4.15f, 0.66f, 35f);
            EmitFlame(Vector3.Lerp(center, tail, 0.55f) + up * 0.95f - right * 0.8f, -right * 3.1f + up * 2.7f - forward * 1.8f, 4.15f, 0.70f, 16f);
            EmitFlame(tail - forward * 1.05f + right * 0.64f + up * 0.40f, right * 2f + up * 1.3f - forward * 4.5f, 4.2f, 0.69f, -29f);

            for (int i = 0; i < 18; i++)
            {
                float side = (i & 1) == 0 ? -1f : 1f;
                Vector3 wing = side < 0f ? leftWing : rightWing;
                Vector3 position = i < 4
                    ? tail - forward * Random.Range(0f, 0.8f)
                    : Vector3.Lerp(center, wing, Random.Range(0.22f, 0.97f));
                Vector3 direction = right * side * Random.Range(0.25f, 1f)
                    + up * Random.Range(0.12f, 0.8f)
                    + forward * Random.Range(-1.25f, 0.6f);
                var particle = new ParticleSystem.EmitParams
                {
                    position = position + Random.insideUnitSphere * 0.35f,
                    velocity = direction.normalized * Random.Range(5f, 12f),
                    startLifetime = Random.Range(0.27f, 0.74f),
                    startSize = Random.Range(0.16f, 0.30f)
                };
                embers.Emit(particle, 1);
            }
        }

        void EmitFlame(Vector3 position, Vector3 velocity, float size, float lifetime, float rotation)
        {
            var particle = new ParticleSystem.EmitParams
            {
                position = position,
                velocity = velocity,
                startSize = size,
                startLifetime = lifetime,
                rotation = rotation
            };
            flame.Emit(particle, 1);
        }

        public void Clear()
        {
            flame.Clear();
            embers.Clear();
        }
    }
}

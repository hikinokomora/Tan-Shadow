using System;
using TanShadow.Player;
using TanShadow.MotionMatchingLab;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;

[DisallowMultipleComponent]
public sealed class SpringPuddleEffects : MonoBehaviour
{
    [Serializable]
    public struct Patch
    {
        public Vector3 center;
        public Vector2 radius;

        public bool Contains(Vector3 point)
        {
            float x = (point.x - center.x) / radius.x;
            float z = (point.z - center.z) / radius.y;
            return x * x + z * z < 1f;
        }
    }

    private static readonly int RipplesId = Shader.PropertyToID("_SpringPuddleHits");

    [SerializeField] private MeshCollider ground;
    [SerializeField] private PlayerController player;
    [SerializeField] private Material dropletMaterial;
    [SerializeField] private Patch[] patches = Array.Empty<Patch>();

    private readonly Vector4[] ripples = new Vector4[8];
    private CharacterController body;
    private MotionLabGuardian guardian;
    private ParticleSystem droplets;
    private Transform leftFoot, rightFoot;
    private Vector3 previous;
    private float stepDistance;
    private float nextContact;
    private int nextRipple;
    private bool left = true;
    private bool leftDown = true, rightDown = true;
    private bool rolling;

    public void Configure(MeshCollider terrain, PlayerController hero, Material waterDrops, Patch[] locations)
    {
        ground = terrain;
        player = hero;
        dropletMaterial = waterDrops;
        patches = locations;
    }

    private void OnEnable()
    {
        ClearEffects();
        if (!player || !ground || !dropletMaterial)
            return;

        previous = player.transform.position;
        body = player.GetComponent<CharacterController>();
        guardian = player.GetComponent<MotionLabGuardian>();
        var animator = player.GetComponentInChildren<Animator>();
        if (animator && animator.isHuman)
        {
            leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
        }
        if (!droplets)
            BuildDroplets();
    }

    private void OnDisable() => ClearEffects();

    private void ClearEffects()
    {
        Array.Clear(ripples, 0, ripples.Length);
        Shader.SetGlobalVectorArray(RipplesId, ripples);
        if (droplets)
            droplets.Clear();
        stepDistance = 0;
        nextContact = 0;
        rolling = false;
        leftDown = rightDown = true;
    }

    private void LateUpdate()
    {
        if (!player || !ground || !droplets || !body)
            return;

        Vector3 root = player.transform.position;
        Vector3 delta = root - previous;
        previous = root;
        bool inputActive = guardian ? guardian.isActiveAndEnabled && guardian.InputEnabled : player.isActiveAndEnabled;
        if (delta.sqrMagnitude > 4f || !inputActive || !body.enabled)
        {
            ClearEffects();
            return;
        }

        delta.y = 0f;
        float distance = delta.magnitude;
        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;

        bool dash = guardian ? guardian.IsDiving : player.State == PlayerState.Dash;
        if (dash && !rolling)
            stepDistance = .48f;
        rolling = dash;
        if (distance < .001f && !dash)
        {
            stepDistance = 0f;
            return;
        }

        float speed = distance / dt;
        bool contacted = !dash && (CheckFoot(leftFoot, ref leftDown, root, speed)
                                   | CheckFoot(rightFoot, ref rightDown, root, speed));
        stepDistance += distance;
        if (contacted)
            stepDistance = 0f;

        // Stride fallback covers clips without a readable foot plant and rolls that enter a puddle.
        if (stepDistance >= (dash ? .44f : .63f) && Time.time >= nextContact)
        {
            stepDistance = 0f;
            Vector3 foot = root + player.transform.right * (left ? -.115f : .115f);
            left = !left;
            TryContact(foot, root.y, speed, dash);
        }
    }

    private bool CheckFoot(Transform foot, ref bool down, Vector3 root, float speed)
    {
        if (!foot)
            return false;
        float height = foot.position.y - root.y;
        if (height > .17f)
            down = false;
        if (down || height > .10f)
            return false;
        down = true;
        return TryContact(foot.position, root.y, speed, false);
    }

    private bool TryContact(Vector3 position, float rootHeight, float speed, bool dash)
    {
        if (Time.time < nextContact)
            return false;
        for (int i = 0; i < patches.Length; i++)
        {
            Patch pool = patches[i];
            if (!pool.Contains(position) || Mathf.Abs(rootHeight - pool.center.y) > .36f)
                continue;
            var origin = new Vector3(position.x, pool.center.y + .42f, position.z);
            if (!ground.Raycast(new Ray(origin, Vector3.down), out var hit, .80f) ||
                pool.center.y - hit.point.y < .016f || rootHeight - hit.point.y > .32f)
                continue;

            nextContact = Time.time + (dash ? .14f : .12f);
            position.y = pool.center.y;
            Emit(position, speed, dash);
            return true;
        }
        return false;
    }

    private void Emit(Vector3 position, float speed, bool dash)
    {
        float strength = dash ? 1f : Mathf.Lerp(.65f, .95f, Mathf.InverseLerp(.4f, 4f, speed));
        ripples[nextRipple] = new Vector4(position.x, position.z, Time.time, strength);
        nextRipple = (nextRipple + 1) % ripples.Length;
        Shader.SetGlobalVectorArray(RipplesId, ripples);

        if (!droplets.isPlaying)
            droplets.Play(false);

        int count = dash ? 28 : Mathf.RoundToInt(Mathf.Lerp(12f, 22f, Mathf.InverseLerp(.4f, 4f, speed)));
        var emit = new ParticleSystem.EmitParams
        {
            position = position + Vector3.up * .023f,
            startColor = new Color(.68f, .89f, .88f, .9f),
            applyShapeToPosition = false
        };
        for (int i = 0; i < count; i++)
        {
            float reach = dash ? 1.22f : 1f;
            Vector2 angle = Random.insideUnitCircle.normalized * Random.Range(.48f, 2.20f) * strength * reach;
            float lift = Random.Range(.92f, 1.63f) * Mathf.Lerp(.84f, 1.08f, strength);
            emit.velocity = new Vector3(angle.x, lift, angle.y);
            emit.startLifetime = Mathf.Clamp(lift * .215f, .20f, .40f);
            emit.startSize = Random.Range(.024f, .059f) * strength;
            droplets.Emit(emit, 1);
        }
    }

    private void BuildDroplets()
    {
        var container = new GameObject("Shared puddle splash emitter");
        container.transform.SetParent(transform, false);
        droplets = container.AddComponent<ParticleSystem>();
        droplets.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = droplets.main;
        main.loop = false;
        main.playOnAwake = false;
        main.maxParticles = 160;
        main.gravityModifier = .84f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var emissions = droplets.emission;
        emissions.enabled = false;
        var shape = droplets.shape;
        shape.enabled = false;
        var glow = droplets.colorOverLifetime;
        glow.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(.9f, .54f), new GradientAlphaKey(0f, 1f) });
        glow.color = gradient;

        var renderer = droplets.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = dropletMaterial;
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.velocityScale = .15f;
        renderer.lengthScale = 1.1f;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }
}


using System.Collections.Generic;
using UnityEngine;

namespace TanShadow.MotionMatchingLab
{
    // Keeps the hammer arm and the hammer outside the Guardian's hip and right thigh.
    // The retargeted swing and the idle carry both bring them a few centimetres into the
    // bulky suit; the arm is swung out from the shoulder just far enough to clear it.
    sealed class GuardianHammerClearance
    {
        const float BinSize = .04f;
        const float MinHeight = -.45f, MaxHeight = .65f, MinDepth = -.35f, MaxDepth = .35f;
        const float Margin = .015f;
        const float ArmThickness = .045f;
        const float MaxSwing = 35f;
        const float SettleTime = .25f;
        const int HammerSamples = 40;

        readonly SkinnedMeshRenderer body, hammer;
        readonly Transform player, pelvis, thigh, shin, upperArm, forearm, hand;
        float[,] hipSurface;
        float thighRadius;
        Vector3[] hammerPoints;
        float swing;
        bool calibrated;

        public bool Valid => body && hammer && pelvis && thigh && shin && upperArm && forearm && hand;

        public GuardianHammerClearance(Animator visual, Transform player, Transform pelvis, Transform thigh, Transform shin,
            Transform upperArm, Transform forearm, Transform hand)
        {
            this.player = player;
            this.pelvis = pelvis;
            this.thigh = thigh;
            this.shin = shin;
            this.upperArm = upperArm;
            this.forearm = forearm;
            this.hand = hand;
            foreach (var renderer in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.name == "Guardian") body = renderer;
                else if (renderer.name.Contains("Sword")) hammer = renderer;
            }
        }

        public void Reset() => swing = 0f;

        public void Apply(float dt, float envelope)
        {
            if (!Valid || envelope <= 0f)
                return;
            if (!calibrated)
                Calibrate();

            float needed = 0f;
            Vector3 shoulder = upperArm.position;
            needed = Mathf.Max(needed, SwingFor(forearm.position, shoulder, ArmThickness));
            needed = Mathf.Max(needed, SwingFor(Vector3.Lerp(forearm.position, hand.position, .5f), shoulder, ArmThickness));
            needed = Mathf.Max(needed, SwingFor(hand.position, shoulder, ArmThickness));
            foreach (Vector3 local in hammerPoints)
                needed = Mathf.Max(needed, SwingFor(hand.TransformPoint(local), shoulder, 0f));

            // The pose is rebuilt every frame, so this is the whole swing needed now. Take it at once
            // (no frame inside the body) and let it fall back slowly so the arm does not flutter.
            needed = Mathf.Min(needed, MaxSwing);
            float settled = dt > 0f ? Mathf.Lerp(swing, needed, 1f - Mathf.Exp(-dt / SettleTime)) : swing;
            swing = Mathf.Max(needed, settled);

            // A positive turn about forward carries a downward arm out to the character's right.
            upperArm.rotation = Quaternion.AngleAxis(swing * envelope, player.forward) * upperArm.rotation;
        }

        // Extra outward swing at the shoulder (degrees) that lifts this point out of the body.
        float SwingFor(Vector3 point, Vector3 shoulder, float thickness)
        {
            float depth = Mathf.Max(HipDepth(point), ThighDepth(point)) + thickness;
            if (depth <= 0f)
                return 0f;
            float lever = Vector3.ProjectOnPlane(point - shoulder, player.forward).magnitude;
            if (lever < .05f)
                return 0f;
            return Mathf.Asin(Mathf.Clamp01((depth + Margin) / lever)) * Mathf.Rad2Deg;
        }

        float HipDepth(Vector3 point)
        {
            Vector3 local = Quaternion.Inverse(player.rotation) * (point - pelvis.position);
            int y = Mathf.FloorToInt((local.y - MinHeight) / BinSize), z = Mathf.FloorToInt((local.z - MinDepth) / BinSize);
            float surface = float.NegativeInfinity;
            for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    int yy = y + dy, zz = z + dz;
                    if (yy >= 0 && zz >= 0 && yy < hipSurface.GetLength(0) && zz < hipSurface.GetLength(1))
                        surface = Mathf.Max(surface, hipSurface[yy, zz]);
                }
            return float.IsNegativeInfinity(surface) ? 0f : surface - local.x;
        }

        float ThighDepth(Vector3 point)
        {
            Vector3 a = thigh.position, b = shin.position;
            Vector3 ab = b - a;
            float t = Mathf.Clamp01(Vector3.Dot(point - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
            float distance = Vector3.Distance(point, a + ab * t);
            // Only the outer side of the thigh matters for a hand hanging beside it.
            Vector3 side = point - (a + ab * t);
            if (Vector3.Dot(side, player.right) < -.02f)
                return 0f;
            return thighRadius - distance;
        }

        void Calibrate()
        {
            calibrated = true;
            var baked = new Mesh();
            body.BakeMesh(baked, true);
            Vector3[] vertices = baked.vertices;
            BoneWeight[] weights = body.sharedMesh.boneWeights;
            Transform[] bones = body.bones;
            Matrix4x4 toWorld = body.transform.localToWorldMatrix;
            Quaternion toBody = Quaternion.Inverse(player.rotation);

            int heights = Mathf.CeilToInt((MaxHeight - MinHeight) / BinSize), depths = Mathf.CeilToInt((MaxDepth - MinDepth) / BinSize);
            hipSurface = new float[heights, depths];
            for (int y = 0; y < heights; y++)
                for (int z = 0; z < depths; z++)
                    hipSurface[y, z] = float.NegativeInfinity;

            var thighDistances = new List<float>();
            Vector3 a = thigh.position, ab = shin.position - thigh.position;
            for (int i = 0; i < vertices.Length; i++)
            {
                Transform bone = bones[weights[i].boneIndex0];
                if (!bone) continue;
                string name = bone.name;
                Vector3 world = toWorld.MultiplyPoint3x4(vertices[i]);
                if (name.StartsWith("DEF-thigh.R"))
                {
                    float t = Mathf.Clamp01(Vector3.Dot(world - a, ab) / ab.sqrMagnitude);
                    thighDistances.Add(Vector3.Distance(world, a + ab * t));
                }
                bool torso = name.Contains("pelvis") || name.Contains("breast")
                    || (name.StartsWith("DEF-spine") && !name.EndsWith(".004") && !name.EndsWith(".005") && !name.EndsWith(".006"));
                if (!torso) continue;
                Vector3 local = toBody * (world - pelvis.position);
                if (local.x <= 0f) continue;
                int y = Mathf.FloorToInt((local.y - MinHeight) / BinSize), z = Mathf.FloorToInt((local.z - MinDepth) / BinSize);
                if (y < 0 || z < 0 || y >= heights || z >= depths) continue;
                hipSurface[y, z] = Mathf.Max(hipSurface[y, z], local.x);
            }
            thighDistances.Sort();
            thighRadius = thighDistances.Count > 0 ? thighDistances[(int)(thighDistances.Count * .9f)] : .1f;

            var hammerMesh = new Mesh();
            hammer.BakeMesh(hammerMesh, true);
            Vector3[] hammerVertices = hammerMesh.vertices;
            Matrix4x4 hammerToWorld = hammer.transform.localToWorldMatrix;
            int step = Mathf.Max(1, hammerVertices.Length / HammerSamples);
            var points = new List<Vector3>();
            for (int i = 0; i < hammerVertices.Length; i += step)
                points.Add(hand.InverseTransformPoint(hammerToWorld.MultiplyPoint3x4(hammerVertices[i])));
            hammerPoints = points.ToArray();
            Object.Destroy(baked);
            Object.Destroy(hammerMesh);
        }
    }
}

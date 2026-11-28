using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using ClipRole = TanShadow.MotionMatchingLab.GuardianLocomotionData.ClipRole;
using Direction = TanShadow.MotionMatchingLab.GuardianLocomotionData.Direction;

namespace TanShadow.MotionMatchingLab.Editor
{
    public static class GuardianLocomotionBaker
    {
        const string IdleLabel = "M_Neutral_Stand_Idle_Loop";
        const string DataPath = MotionLibraryBaker.Folder + "/Data/Guardian Locomotion.asset";
        const int SampleRate = 30;

        static readonly string[] SourceBoneNames =
        {
            "thigh_l", "calf_l", "foot_l", "ball_l",
            "thigh_r", "calf_r", "foot_r", "ball_r",
            "pelvis", "pelvis", "spine_05", "spine_05",
            "clavicle_l", "clavicle_l", "upperarm_l", "lowerarm_l",
            "clavicle_r", "clavicle_r", "upperarm_r", "lowerarm_r"
        };

        static readonly string[] GuardianBoneNames =
        {
            "DEF-thigh.L", "DEF-shin.L", "DEF-foot.L", "DEF-toe.L",
            "DEF-thigh.R", "DEF-shin.R", "DEF-foot.R", "DEF-toe.R",
            "ORG-spine", "DEF-spine", "ORG-spine.003", "DEF-spine.003",
            "ORG-shoulder.L", "DEF-shoulder.L", "DEF-upper_arm.L", "DEF-forearm.L",
            "ORG-shoulder.R", "DEF-shoulder.R", "DEF-upper_arm.R", "DEF-forearm.R"
        };

        [MenuItem("Tools/Tan Shadow/Motion Matching Lab/Bake Guardian Locomotion")]
        public static void BakeCurrentScene()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (scene.path != MotionLabBuilder.ScenePath || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Open MotionMatchingLab in Edit Mode.");

            var guardian = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<MotionLabGuardian>(true)).SingleOrDefault();
            if (!guardian)
                throw new InvalidOperationException("The scene is missing its Guardian controller.");

            var configuration = new SerializedObject(guardian);
            var visual = configuration.FindProperty("visual").objectReferenceValue as Animator;
            var holder = configuration.FindProperty("visualOffset").objectReferenceValue as Transform;
            var visualRoot = configuration.FindProperty("visualRoot").objectReferenceValue as Transform;
            var nativeClips = configuration.FindProperty("clips");
            var guardianIdle = nativeClips.arraySize > (int)MotionLabGuardian.Clip.Idle
                ? nativeClips.GetArrayElementAtIndex((int)MotionLabGuardian.Clip.Idle).objectReferenceValue as AnimationClip
                : null;
            if (!visual || !holder || holder.parent != guardian.transform || !visual.transform.IsChildOf(holder)
                || !visualRoot || !visualRoot.IsChildOf(visual.transform) || !guardianIdle)
                throw new InvalidOperationException("The Guardian visual hierarchy and native idle clip must be configured.");

            var database = AssetDatabase.LoadAssetAtPath<MotionDatabase>(MotionLibraryBaker.DatabasePath);
            var sourceModel = AssetDatabase.LoadAssetAtPath<GameObject>(MotionLibraryBaker.RigPath);
            if (!database || !sourceModel || database.Clips == null || database.Frames == null)
                throw new InvalidOperationException("The baked mannequin motion database and source rig are required.");

            var selected = database.Clips.Select((clip, index) =>
                {
                    ClipRole? role = SelectRole(clip, out Direction direction, out Direction fromDirection, out Gait fromGait);
                    return (clip, index, role, direction, fromDirection, fromGait);
                })
                .Where(entry => entry.role.HasValue)
                .OrderBy(entry => entry.role == ClipRole.Idle ? 0 : 1)
                .ToArray();
            var idle = selected.SingleOrDefault(entry => entry.role == ClipRole.Idle).clip;
            if (idle == null || !idle.loop)
                throw new InvalidOperationException("The source database is missing the standing idle loop.");
            foreach (Gait gait in new[] { Gait.Walk, Gait.Run })
                foreach (Direction direction in Enum.GetValues(typeof(Direction)))
                    foreach (ClipRole role in new[] { ClipRole.Start, ClipRole.Loop, ClipRole.Stop })
                        if (!selected.Any(entry => entry.clip.gait == gait && entry.direction == direction && entry.role == role))
                            throw new InvalidOperationException($"Missing {gait} {direction} {role} in the source database.");

            var existing = AssetDatabase.LoadMainAssetAtPath(DataPath);
            if (existing && !(existing is GuardianLocomotionData))
                throw new InvalidOperationException("The Guardian locomotion asset path is already occupied.");

            var entries = new GuardianLocomotionData.Entry[selected.Length];
            string[] bonePaths;
            float idleToeHeight;
            var framesByClip = database.Frames.ToLookup(frame => frame.clip);
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var mannequin = (GameObject)PrefabUtility.InstantiatePrefab(sourceModel, preview);
                var sourceRoot = MotionLibraryBaker.Bone(mannequin, "root");
                Transform[] sourceBones = FindBones(mannequin, SourceBoneNames);

                var previewHolder = Object.Instantiate(holder.gameObject,
                    new InstantiateParameters { scene = preview, worldSpace = false }).transform;
                previewHolder.SetLocalPositionAndRotation(holder.localPosition, holder.localRotation);
                previewHolder.localScale = holder.localScale;
                var visualPath = AnimationUtility.CalculateTransformPath(visual.transform, holder);
                var previewVisual = visual.transform == holder ? previewHolder : previewHolder.Find(visualPath);
                var previewRoot = previewVisual.Find(AnimationUtility.CalculateTransformPath(visualRoot, visual.transform));
                Transform[] targetBones = FindBones(previewVisual.gameObject, GuardianBoneNames);
                if (targetBones.Length != GuardianLocomotionData.BoneCount)
                    throw new InvalidOperationException("The Guardian bone bindings are out of date.");
                bonePaths = targetBones.Select(bone => AnimationUtility.CalculateTransformPath(bone, previewVisual)).ToArray();

                Vector3 targetRootBind = previewRoot.position;
                guardianIdle.SampleAnimation(previewVisual.gameObject, 0f);
                idleToeHeight = LowestToeHeight(targetBones) + targetRootBind.y - previewRoot.position.y;
                Quaternion[] targetIdleRotations = targetBones.Select(bone => bone.rotation).ToArray();
                Transform leftShoulder = MotionLibraryBaker.Bone(previewVisual.gameObject, "DEF-upper_arm.L");
                Transform rightShoulder = MotionLibraryBaker.Bone(previewVisual.gameObject, "DEF-upper_arm.R");
                Vector3 chestForward = Vector3.Cross(rightShoulder.position - leftShoulder.position, Vector3.up);
                var straightenChest = Quaternion.Euler(0f, -Mathf.Atan2(chestForward.x, chestForward.z) * Mathf.Rad2Deg, 0f);
                for (int i = Array.IndexOf(GuardianBoneNames, "ORG-spine.003"); i < targetBones.Length; i++)
                    targetIdleRotations[i] = straightenChest * targetIdleRotations[i];

                idle.animation.SampleAnimation(mannequin, 0f);
                var inverseNeutralRoot = Quaternion.Inverse(sourceRoot.localRotation);
                var sourceFacing = SourceFacing(mannequin.transform, sourceRoot, inverseNeutralRoot);
                var idleCorrections = new Quaternion[sourceBones.Length];
                for (int i = 0; i < idleCorrections.Length; i++)
                    idleCorrections[i] = Quaternion.Inverse(sourceFacing * sourceBones[i].rotation) * targetIdleRotations[i];
                float sourceIdleToeHeight = SourceToeHeight(mannequin.transform, sourceRoot, sourceBones);
                Transform sourceLeftArm = MotionLibraryBaker.Bone(mannequin, "upperarm_l");
                Transform sourceRightArm = MotionLibraryBaker.Bone(mannequin, "upperarm_r");
                float sourceIdleChestYaw = ChestYaw(sourceFacing, sourceLeftArm, sourceRightArm);
                float sourceHips = mannequin.transform.InverseTransformPoint(MotionLibraryBaker.Bone(mannequin, "pelvis").position).y;
                if (!float.IsFinite(idleToeHeight) || !float.IsFinite(sourceIdleToeHeight) || sourceHips - sourceIdleToeHeight < .5f)
                    throw new InvalidOperationException("The source idle pose must use upright metre-scale coordinates.");

                for (int i = 0; i < selected.Length; i++)
                {
                    var source = selected[i];
                    MotionFrame[] frames = framesByClip[source.index].ToArray();
                    if (frames.Length == 0)
                        throw new InvalidOperationException("No motion frames for " + source.clip.label);
                    for (int f = 0; f < frames.Length; f++)
                        frames[f].clip = i;

                    entries[i] = BakeClip(mannequin, sourceRoot, sourceBones, inverseNeutralRoot, idleCorrections,
                        sourceIdleToeHeight, sourceLeftArm, sourceRightArm, sourceIdleChestYaw,
                        source.clip, source.role.Value, source.direction, frames);
                    entries[i].fromDirection = source.fromDirection;
                    entries[i].fromGait = source.fromGait;
                }
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }

            var data = existing as GuardianLocomotionData;
            if (!data)
            {
                data = ScriptableObject.CreateInstance<GuardianLocomotionData>();
                data.SetData(entries, bonePaths, idleToeHeight);
                AssetDatabase.CreateAsset(data, DataPath);
            }
            else
            {
                data.SetData(entries, bonePaths, idleToeHeight);
                EditorUtility.SetDirty(data);
            }
            AssetDatabase.SaveAssetIfDirty(data);

            Undo.RecordObject(guardian, "Assign Guardian locomotion");
            guardian.ConfigureLocomotion(data);
            PrefabUtility.RecordPrefabInstancePropertyModifications(guardian);
            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log($"Guardian locomotion baked from {entries.Length} clips ({entries.Sum(entry => entry.frames.Length)} match frames).");
        }

        static ClipRole? SelectRole(MotionClip clip, out Direction direction, out Direction fromDirection, out Gait fromGait)
        {
            direction = fromDirection = Direction.Forward;
            fromGait = clip.gait;
            if (clip.kind != MotionKind.Ground || !clip.animation)
                return null;
            if (clip.gait == Gait.Idle)
                return clip.label == IdleLabel ? ClipRole.Idle
                    : clip.label.StartsWith("M_Neutral_Stand_Turn_", StringComparison.Ordinal) ? ClipRole.Turn : null;
            if (clip.gait != Gait.Walk && clip.gait != Gait.Run && clip.gait != Gait.Sprint)
                return null;

            string prefix = $"M_Neutral_{clip.gait}_";
            if (!clip.label.StartsWith(prefix, StringComparison.Ordinal))
            {
                string[] transition = clip.label.Split('_');
                return transition.Length == 7 && transition[2] == "Transition" && transition[4] == "to"
                    && Enum.TryParse(transition[3], out fromGait) && transition[5] == clip.gait.ToString()
                    && (fromGait is Gait.Walk or Gait.Run or Gait.Sprint) && KeepsHeading(clip)
                    ? ClipRole.Transition : null;
            }
            string[] parts = clip.label.Substring(prefix.Length).Split('_');
            if (parts.Length < 2)
                return null;
            if (parts.Length == 4 && parts[0] == "Turn" && !clip.loop)
                return ClipRole.Turn;
            if (parts[0] == "Loop" && clip.loop)
            {
                if (parts.Length == 2 && TryDirection(parts[1], out direction))
                    return ClipRole.Loop;
                if (parts.Length == 3 && parts[1] == "Strafe" && TryDirection(parts[2], out direction))
                    return ClipRole.Loop;
                if (parts.Length == 3 && parts[2] == "offset" && TryDirection(parts[1], out direction))
                    return ClipRole.Loop;
                if (parts.Length == 4 && parts[1] == "F" && (parts[2] is "L" or "R") && parts[3] == "20")
                    return ClipRole.Loop;
            }
            if (parts.Length == 4 && (parts[0] is "Pivot" or "Box" or "Diamond" or "Hourglass" or "Prism")
                && TryDirection(parts[1], out fromDirection) && TryDirection(parts[2], out direction)
                && fromDirection != direction && KeepsHeading(clip))
                return ClipRole.Transition;
            if (parts.Length == 3 && !clip.loop && TryDirection(parts[1], out direction)
                && (parts[2] is "Lfoot" or "Rfoot"))
            {
                if (parts[0] == "Start")
                    return ClipRole.Start;
                if (parts[0] == "Stop")
                    return ClipRole.Stop;
            }
            return null;
        }

        static bool KeepsHeading(MotionClip clip) =>
            clip.root.All(frame => Mathf.Abs(Mathf.DeltaAngle(clip.root[0].yaw, frame.yaw)) <= 8f);

        static bool TryDirection(string code, out Direction direction)
        {
            direction = code switch
            {
                "F" => Direction.Forward,
                "FR" => Direction.ForwardRight,
                "RL" or "RR" => Direction.Right,
                "BR" => Direction.BackRight,
                "B" => Direction.Back,
                "BL" => Direction.BackLeft,
                "LL" or "LR" => Direction.Left,
                "FL" => Direction.ForwardLeft,
                _ => (Direction)(-1)
            };
            return (int)direction >= 0;
        }

        static Transform[] FindBones(GameObject model, string[] names)
        {
            Transform[] all = model.GetComponentsInChildren<Transform>(true);
            return names.Select(name => all.SingleOrDefault(bone => bone.name == name)
                ?? throw new InvalidOperationException($"{model.name} is missing {name}.")).ToArray();
        }

        static GuardianLocomotionData.Entry BakeClip(GameObject mannequin, Transform sourceRoot,
            Transform[] sourceBones, Quaternion inverseNeutralRoot, Quaternion[] idleCorrections,
            float sourceIdleToeHeight, Transform sourceLeftArm, Transform sourceRightArm, float sourceIdleChestYaw,
            MotionClip clip, ClipRole role, Direction direction, MotionFrame[] frames)
        {
            int count = Mathf.CeilToInt(clip.Length * SampleRate) + 1;
            float step = clip.Length / (count - 1);
            var rotations = new Quaternion[count * sourceBones.Length];
            var footLifts = new float[count];
            int chestBone = Array.IndexOf(GuardianBoneNames, "ORG-spine.003");
            for (int i = 0; i < count; i++)
            {
                clip.animation.SampleAnimation(mannequin, i == count - 1 ? clip.Length : i * step);
                var facing = SourceFacing(mannequin.transform, sourceRoot, inverseNeutralRoot);
                footLifts[i] = Mathf.Clamp(SourceToeHeight(mannequin.transform, sourceRoot, sourceBones)
                    - sourceIdleToeHeight, -.05f, .30f);
                // Keep a portion of the authored torso swing without inheriting the source stance bias.
                float chestDelta = Mathf.DeltaAngle(sourceIdleChestYaw, ChestYaw(facing, sourceLeftArm, sourceRightArm));
                var chestCentering = Quaternion.Euler(0f, -.80f * chestDelta, 0f);
                int offset = i * sourceBones.Length;
                for (int bone = 0; bone < sourceBones.Length; bone++)
                {
                    var rotation = (facing * sourceBones[bone].rotation * idleCorrections[bone]).normalized;
                    if (bone >= chestBone)
                        rotation = chestCentering * rotation;
                    if (i > 0 && Quaternion.Dot(rotation, rotations[offset + bone - sourceBones.Length]) < 0f)
                        rotation = new Quaternion(-rotation.x, -rotation.y, -rotation.z, -rotation.w);
                    rotations[offset + bone] = rotation;
                }
            }

            Vector3 travel = clip.SampleRoot(clip.Length).position - clip.SampleRoot(0f).position;
            var entry = new GuardianLocomotionData.Entry
            {
                label = clip.label, gait = clip.gait, loop = clip.loop, role = role, length = clip.Length,
                direction = direction, authoredSpeed = new Vector2(travel.x, travel.z).magnitude / clip.Length,
                sampleStep = step, frames = frames, rotations = rotations, footLifts = footLifts
            };
            if (role == ClipRole.Turn)
                BakeTurnCurve(clip, entry, count);
            return entry;
        }

        static void BakeTurnCurve(MotionClip clip, GuardianLocomotionData.Entry entry, int count)
        {
            var yaw = new float[count];
            float previous = clip.SampleRoot(0f).yaw;
            for (int i = 1; i < count; i++)
            {
                float next = clip.SampleRoot(i * entry.sampleStep).yaw;
                yaw[i] = yaw[i - 1] + Mathf.DeltaAngle(previous, next);
                previous = next;
            }

            entry.turnAngle = yaw[count - 1];
            if (Mathf.Abs(entry.turnAngle) < 30f)
                throw new InvalidOperationException("Missing a usable turning angle in " + clip.label);

            float sign = Mathf.Sign(entry.turnAngle);
            for (int i = 1; i < count; i++)
                yaw[i] = sign * Mathf.Max(yaw[i - 1] * sign, yaw[i] * sign);

            int first = Array.FindIndex(yaw, sample => sample * sign > 1.5f);
            int last = Array.FindIndex(yaw, sample => sample * sign > Mathf.Abs(entry.turnAngle) - 1f);
            entry.turnYaw = yaw;
            entry.turnStart = Mathf.Max(0f, first * entry.sampleStep - .13f);
            entry.turnEnd = Mathf.Min(entry.length, last * entry.sampleStep + .09f);
        }

        static float ChestYaw(Quaternion toHeading, Transform leftArm, Transform rightArm)
        {
            Vector3 forward = Vector3.Cross(toHeading * (rightArm.position - leftArm.position), Vector3.up);
            return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        static Quaternion SourceFacing(Transform mannequin, Transform root, Quaternion inverseNeutralRoot)
        {
            // Imported takes convert the mannequin root from FBX Z-up to Y-up during sampling.
            // In the sampled model's axes, remove just the heading and keep that conversion.
            Vector3 heading = root.localRotation * inverseNeutralRoot * Vector3.forward;
            float yaw = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg;
            return Quaternion.Euler(0f, -yaw, 0f) * Quaternion.Inverse(mannequin.rotation);
        }

        static float LowestToeHeight(Transform[] bones) => Mathf.Min(bones[GuardianLocomotionData.LeftToe].position.y, bones[GuardianLocomotionData.RightToe].position.y);

        static float SourceToeHeight(Transform mannequin, Transform root, Transform[] bones) =>
            Mathf.Min(mannequin.InverseTransformPoint(bones[GuardianLocomotionData.LeftToe].position).y,
                mannequin.InverseTransformPoint(bones[GuardianLocomotionData.RightToe].position).y) - root.localPosition.y;
    }
}

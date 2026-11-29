using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShadowTan.Player;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace ShadowTan.EditorTools
{
    // Ставит персонажа Guardian (KaVQ, _Game/TestMotionmatching 1/Guardian) в префаб Heroine:
    // модель с мечом, AC_Guardian из его клипов и фиксатор root (§9.2, §9.7). Повторный запуск
    // пересобирает контроллер и Visual. Клипы читаются из FBX как есть; в импорт Walk/Run
    // добавляются только события Footstep.
    public static class HeroineGuardianSetup
    {
        const string GuardianFolder = "Assets/_Game/TestMotionmatching 1/Guardian";
        const string ClipsFolder = GuardianFolder + "/Clips";
        const string OutFolder = "Assets/_Project/Art/Characters/Heroine/Animations/Guardian";
        const string ControllerPath = OutFolder + "/AC_Guardian.controller";
        const string RollClipPath = OutFolder + "/A_Guardian_Roll.anim";
        const string PrefabPath = "Assets/_Project/Prefabs/Player/Heroine.prefab";
        const string ConfigPath = "Assets/_Project/Data/Player/PlayerConfig.asset";
        const string VisualName = "Visual";
        const string ModelName = "Guardian";
        const string RootBoneName = "root";
        const float TransitionTime = 0.08f;
        const float BakeFrameRate = 30f;

        // Полные нырок и подъём с коротким перекрытием, без вырезания приземления.
        // В режиме Dive Dodge клип играет с исходной скоростью, движение заканчивается до подъёма.
        const float DiveFrom = 0f;
        const float RiseFrom = 0f;
        const float RollCrossfade = 0.05f;

        // Допуск прореживания ключей запечённого кувырка (компоненты кватерниона и метры).
        const float ReduceTolerance = 0.0005f;

        // Касание пола: ступня ниже минимума клипа плюс допуск, м.
        const float FootContactTolerance = 0.03f;
        const float FootLiftHeight = 0.05f;

        sealed class GuardianClips
        {
            public AnimationClip Idle, Walk, Run, RightSlash, Dive, Rise, Hang, Stab;
        }

        [MenuItem("ShadowTan/Setup/Player/Dive Dodge")]
        public static void SetupDiveDodge()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Выйди из Play Mode.");
            var config = AssetDatabase.LoadAssetAtPath<PlayerConfig>(ConfigPath);
            var clips = LoadClips();
            var roll = BakeRoll(clips.Dive, clips.Rise);
            config.diveDodge = true;
            config.rollDuration = roll.length;
            EditorUtility.SetDirty(config);
            BuildController(clips, roll, config, AssetDatabase.LoadAssetAtPath<GameObject>(ClipsFolder + "/Idle.fbx"));
            AssetDatabase.SaveAssets();
            Debug.Log($"ShadowTan: рывок-нырок {roll.length:F2} с, исходные Dive + Rise без ускорения.");
        }

        [MenuItem("ShadowTan/Setup/Player/Guardian Heroine")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Выйди из Play Mode.");

            var config = AssetDatabase.LoadAssetAtPath<PlayerConfig>(ConfigPath)
                         ?? throw new InvalidOperationException("Нет " + ConfigPath);
            var modelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ClipsFolder + "/Idle.fbx")
                             ?? throw new InvalidOperationException("Нет " + ClipsFolder + "/Idle.fbx");

            EnsureFolder(OutFolder);
            AddFootstepEvents("Walk", modelAsset);
            AddFootstepEvents("Run", modelAsset);

            var clips = LoadClips();
            var roll = BakeRoll(clips.Dive, clips.Rise);
            var controller = BuildController(clips, roll, config, modelAsset);
            ReplaceVisual(modelAsset, controller, clips.Idle);

            AssetDatabase.SaveAssets();
            Debug.Log("ShadowTan: Guardian поставлен в " + PrefabPath + ", контроллер " + ControllerPath);
        }

        static GuardianClips LoadClips()
        {
            return new GuardianClips
            {
                Idle = Clip("Idle"),
                Walk = Clip("Walk"),
                Run = Clip("Run"),
                RightSlash = Clip("Right_Hand_Sword_Slash"),
                Dive = Clip("Dive_Forward"),
                Rise = Clip("Get_Up"),
                Hang = Clip("Bar_Hang_Idle"),
                Stab = Clip("Hang_Stab_R")
            };
        }

        static AnimationClip Clip(string file)
        {
            var path = $"{ClipsFolder}/{file}.fbx";
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                       .FirstOrDefault(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal))
                   ?? throw new InvalidOperationException("Нет клипа в " + path);
        }

        static void AddFootstepEvents(string file, GameObject modelAsset)
        {
            var path = $"{ClipsFolder}/{file}.fbx";
            var importer = AssetImporter.GetAtPath(path) as ModelImporter
                           ?? throw new InvalidOperationException("Нет " + path);
            var entries = importer.clipAnimations;
            if (entries.Length == 0) entries = importer.defaultClipAnimations;
            if (entries.Length != 1) throw new InvalidOperationException("Ожидался один клип в " + path);

            var events = entries[0].events ?? Array.Empty<AnimationEvent>();
            var times = FootContacts(Clip(file), modelAsset);
            var kept = events.Where(e => e.functionName != nameof(PlayerAnimatorBridge.Footstep));
            var footsteps = times.Select(t => new AnimationEvent { functionName = nameof(PlayerAnimatorBridge.Footstep), time = t });
            var merged = kept.Concat(footsteps).OrderBy(e => e.time).ToArray();

            if (SameEvents(events, merged)) return;
            entries[0].events = merged;
            importer.clipAnimations = entries;
            importer.SaveAndReimport();
        }

        // Нормализованные моменты, когда ступня доходит до пола.
        static List<float> FootContacts(AnimationClip clip, GameObject modelAsset)
        {
            var result = new List<float>();
            var sample = UnityEngine.Object.Instantiate(modelAsset);
            sample.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var frames = Mathf.Max(2, Mathf.RoundToInt(clip.length * clip.frameRate) + 1);
                foreach (var footName in new[] { "DEF-foot.L", "DEF-foot.R" })
                {
                    var foot = FindBone(sample, footName);
                    var heights = new float[frames];
                    for (var i = 0; i < frames; i++)
                    {
                        clip.SampleAnimation(sample, clip.length * i / (frames - 1));
                        heights[i] = foot.position.y;
                    }

                    // Гистерезис: шаг засчитывается снова, только когда ступня заметно поднялась.
                    var floor = heights.Min() + FootContactTolerance;
                    var armed = heights[0] > floor + FootLiftHeight;
                    for (var i = 1; i < frames; i++)
                    {
                        if (armed && heights[i] <= floor)
                        {
                            result.Add((float)i / (frames - 1));
                            armed = false;
                        }
                        else if (heights[i] > floor + FootLiftHeight)
                        {
                            armed = true;
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(sample);
            }

            result.Sort();
            return result;
        }

        static bool SameEvents(AnimationEvent[] a, AnimationEvent[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i].functionName != b[i].functionName || Mathf.Abs(a[i].time - b[i].time) > 0.0001f) return false;
            }

            return true;
        }

        static AnimationClip BakeRoll(AnimationClip dive, AnimationClip rise)
        {
            var diveLength = dive.length - DiveFrom;
            var riseLength = rise.length - RiseFrom;
            var length = diveLength + riseLength - RollCrossfade;
            var frames = Mathf.CeilToInt(length * BakeFrameRate) + 1;

            var bindings = AnimationUtility.GetCurveBindings(dive)
                .Union(AnimationUtility.GetCurveBindings(rise))
                .ToArray();
            var diveCurves = bindings.Select(b => AnimationUtility.GetEditorCurve(dive, b)).ToArray();
            var riseCurves = bindings.Select(b => AnimationUtility.GetEditorCurve(rise, b)).ToArray();
            var values = new float[bindings.Length][];

            for (var f = 0; f < frames; f++)
            {
                var t = Mathf.Min(length, f / BakeFrameRate);
                var blendStart = diveLength - RollCrossfade;
                var weight = Mathf.Clamp01((t - blendStart) / RollCrossfade);
                var diveTime = DiveFrom + Mathf.Min(t, diveLength);
                var riseTime = RiseFrom + Mathf.Max(0f, t - blendStart);

                for (var c = 0; c < bindings.Length; c++)
                {
                    values[c] ??= new float[frames];
                    var a = diveCurves[c]?.Evaluate(diveTime) ?? riseCurves[c].Evaluate(riseTime);
                    var b = riseCurves[c]?.Evaluate(riseTime) ?? a;
                    values[c][f] = Mathf.Lerp(a, b, weight);
                }

                FixQuaternionSigns(bindings, diveCurves, riseCurves, values, f, diveTime, riseTime, weight);
            }

            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(RollClipPath);
            if (clip == null)
            {
                clip = new AnimationClip();
                AssetDatabase.CreateAsset(clip, RollClipPath);
            }

            clip.ClearCurves();
            clip.frameRate = BakeFrameRate;
            var curves = new AnimationCurve[bindings.Length];
            for (var c = 0; c < bindings.Length; c++)
                curves[c] = ToCurve(values[c], length);
            AnimationUtility.SetEditorCurves(clip, bindings, curves);

            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = false;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            EditorUtility.SetDirty(clip);
            return clip;
        }

        // Линейное смешивание кватернионов с разными знаками выворачивает кость: в зоне перекрытия
        // второй кватернион берётся в той же полусфере, что и первый.
        static void FixQuaternionSigns(EditorCurveBinding[] bindings, AnimationCurve[] diveCurves, AnimationCurve[] riseCurves,
            float[][] values, int frame, float diveTime, float riseTime, float weight)
        {
            if (weight <= 0f || weight >= 1f) return;

            for (var c = 0; c + 3 < bindings.Length; c++)
            {
                if (bindings[c].propertyName != "m_LocalRotation.x") continue;
                var path = bindings[c].path;
                if (bindings[c + 1].path != path || bindings[c + 3].path != path ||
                    bindings[c + 3].propertyName != "m_LocalRotation.w")
                    continue;
                if (diveCurves[c] == null || riseCurves[c] == null) continue;

                var dot = 0f;
                for (var k = 0; k < 4; k++)
                    dot += diveCurves[c + k].Evaluate(diveTime) * riseCurves[c + k].Evaluate(riseTime);
                if (dot >= 0f) continue;

                for (var k = 0; k < 4; k++)
                {
                    values[c + k][frame] = Mathf.Lerp(diveCurves[c + k].Evaluate(diveTime),
                        -riseCurves[c + k].Evaluate(riseTime), weight);
                }
            }
        }

        // Ключ остаётся, только если без него линейная интерполяция ошибается больше допуска:
        // клип хранится текстом, полный запек весил бы около 10 МБ.
        static AnimationCurve ToCurve(float[] samples, float length)
        {
            var min = samples.Min();
            var max = samples.Max();
            if (max - min < 1e-6f)
                return AnimationCurve.Constant(0f, length, samples[0]);

            var kept = new List<int> { 0 };
            for (var i = 1; i < samples.Length - 1; i++)
            {
                var from = kept[kept.Count - 1];
                for (var j = from + 1; j <= i; j++)
                {
                    var t = (float)(j - from) / (i + 1 - from);
                    if (Mathf.Abs(Mathf.Lerp(samples[from], samples[i + 1], t) - samples[j]) <= ReduceTolerance) continue;
                    kept.Add(i);
                    break;
                }
            }

            kept.Add(samples.Length - 1);
            var curve = new AnimationCurve(kept.Select(i => new Keyframe(Mathf.Min(length, i / BakeFrameRate), samples[i])).ToArray());
            for (var i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
            }

            return curve;
        }

        static AnimatorController BuildController(GuardianClips clips, AnimationClip roll, PlayerConfig config, GameObject modelAsset)
        {
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            if (controller == null)
            {
                controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            }
            else
            {
                foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(ControllerPath))
                {
                    if (sub != controller && !(sub is AnimatorController)) UnityEngine.Object.DestroyImmediate(sub, true);
                }

                controller.parameters = Array.Empty<AnimatorControllerParameter>();
                controller.layers = Array.Empty<AnimatorControllerLayer>();
                controller.AddLayer("Base Layer");
            }

            // Имена параметров — как в AC_Heroine и PlayerAnimatorBridge.
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            controller.AddParameter("Grounded", AnimatorControllerParameterType.Bool);
            controller.AddParameter("State", AnimatorControllerParameterType.Int);
            controller.AddParameter("Roll", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Attack", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Grab", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Stab", AnimatorControllerParameterType.Trigger);

            var machine = controller.layers[0].stateMachine;
            var walkSpeed = RootSpeed(clips.Walk, modelAsset);
            var runSpeed = RootSpeed(clips.Run, modelAsset);

            foreach (PlayerStateId id in Enum.GetValues(typeof(PlayerStateId)))
            {
                AnimatorState state;
                switch (id)
                {
                    case PlayerStateId.Locomote:
                        state = controller.CreateBlendTreeInController(id.ToString(), out var tree, 0);
                        tree.name = "Idle Walk Run";
                        tree.blendType = BlendTreeType.Simple1D;
                        tree.blendParameter = "Speed";
                        tree.useAutomaticThresholds = false;
                        tree.AddChild(clips.Idle, 0f);
                        tree.AddChild(clips.Walk, walkSpeed);
                        tree.AddChild(clips.Run, runSpeed);
                        if (config.runSpeed > runSpeed + 0.01f)
                        {
                            tree.AddChild(clips.Run, config.runSpeed);
                            var children = tree.children;
                            children[children.Length - 1].timeScale = config.runSpeed / runSpeed;
                            tree.children = children;
                        }

                        break;
                    case PlayerStateId.Roll:
                        state = AddState(machine, id, roll, roll.length / config.rollDuration);
                        break;
                    case PlayerStateId.Attack:
                        state = AddState(machine, id, clips.RightSlash, clips.RightSlash.length / config.attackDuration);
                        break;
                    case PlayerStateId.Hang:
                        state = AddState(machine, id, clips.Hang, 1f);
                        break;
                    case PlayerStateId.HangAttack:
                        state = AddState(machine, id, clips.Stab, clips.Stab.length / config.attackDuration);
                        break;
                    case PlayerStateId.HangStab:
                        state = AddState(machine, id, clips.Stab, clips.Stab.length / config.stabDuration);
                        break;
                    default:
                        // Disabled, Dead и Fall: отдельного клипа падения в наборе нет.
                        state = AddState(machine, id, clips.Idle, 1f);
                        break;
                }

                var transition = machine.AddAnyStateTransition(state);
                transition.AddCondition(AnimatorConditionMode.Equals, (int)id, "State");
                transition.duration = TransitionTime;
                transition.hasExitTime = false;
                transition.canTransitionToSelf = false;
                if (id == PlayerStateId.Disabled) machine.defaultState = state;
            }

            EditorUtility.SetDirty(controller);
            return controller;
        }

        static AnimatorState AddState(AnimatorStateMachine machine, PlayerStateId id, Motion motion, float speed)
        {
            var state = machine.AddState(id.ToString());
            state.motion = motion;
            state.speed = speed;
            state.writeDefaultValues = true;
            return state;
        }

        // Скорость, с которой клип увозит root: под неё подстраивается порог бленда бега.
        static float RootSpeed(AnimationClip clip, GameObject modelAsset)
        {
            var sample = UnityEngine.Object.Instantiate(modelAsset);
            sample.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var root = FindBone(sample, RootBoneName);
                clip.SampleAnimation(sample, 0f);
                var start = root.position;
                clip.SampleAnimation(sample, clip.length);
                var travel = root.position - start;
                travel.y = 0f;
                return travel.magnitude / clip.length;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(sample);
            }
        }

        static void ReplaceVisual(GameObject modelAsset, AnimatorController controller, AnimationClip idle)
        {
            var body = AssetDatabase.LoadAssetAtPath<Material>(GuardianFolder + "/Guardian Armor.mat");
            var swordMaterial = AssetDatabase.LoadAssetAtPath<Material>(GuardianFolder + "/Guardian Sword.mat");

            // В AnimationMode (превью позы PlayerEditModePose, в том числе зависшее после перезагрузки
            // домена) Animator сохранялся в префаб выключенным.
            foreach (var driver in Resources.FindObjectsOfTypeAll<AnimationModeDriver>())
            {
                if (AnimationMode.InAnimationMode(driver)) AnimationMode.StopAnimationMode(driver);
            }

            var prefab = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                var bridge = prefab.GetComponent<PlayerAnimatorBridge>();
                if (bridge == null) throw new InvalidOperationException("На Heroine нет PlayerAnimatorBridge");

                var old = prefab.transform.Find(VisualName);
                var localPosition = old != null ? old.localPosition : Vector3.zero;
                var localRotation = old != null ? old.localRotation : Quaternion.identity;
                var siblingIndex = old != null ? old.GetSiblingIndex() : 0;
                if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);

                var visual = new GameObject(VisualName).transform;
                visual.SetParent(prefab.transform, false);
                visual.SetLocalPositionAndRotation(localPosition, localRotation);
                visual.SetSiblingIndex(siblingIndex);

                var model = (GameObject)PrefabUtility.InstantiatePrefab(modelAsset, visual);
                model.name = ModelName;
                model.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

                var animator = model.GetComponent<Animator>();
                if (animator == null) animator = model.AddComponent<Animator>();
                animator.enabled = true;
                animator.runtimeAnimatorController = controller;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var material = skin.name.IndexOf("Sword", StringComparison.OrdinalIgnoreCase) >= 0 ? swordMaterial : body;
                    if (material != null)
                        skin.sharedMaterials = Enumerable.Repeat(material, Math.Max(1, skin.sharedMaterials.Length)).ToArray();
                    // Root уезжает с клипом и возвращается фиксатором: границы по кадру анимации неверны.
                    skin.updateWhenOffscreen = true;
                }

                var events = model.AddComponent<PlayerAnimationEvents>();
                SetReference(events, "bridge", bridge);

                // Вторичная физика из лаборатории KaVQ (Assembly-CSharp, поэтому по имени типа).
                AddComponentByName(model, "GuardianSecondaryMotion");
                if (HasBone(model, "Sword_Grip") && HasBone(model, "Rope_Tip"))
                    AddComponentByName(model, "SwordRopePhysics");

                var rootBone = FindBone(model, RootBoneName);
                var rootLock = visual.gameObject.AddComponent<VisualRootLock>();
                rootLock.Configure(model.transform, rootBone, visual.InverseTransformPoint(rootBone.position));

                foreach (var t in visual.GetComponentsInChildren<Transform>(true))
                    t.gameObject.layer = prefab.layer;

                SetReference(bridge, "animator", animator);
                var editPose = prefab.GetComponent<PlayerEditModePose>();
                if (editPose != null)
                {
                    SetReference(editPose, "animator", animator);
                    SetReference(editPose, "idleClip", idle);
                }

                PrefabUtility.SaveAsPrefabAsset(prefab, PrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(prefab);
            }
        }

        static void AddComponentByName(GameObject target, string typeName)
        {
            var type = TypeCache.GetTypesDerivedFrom<MonoBehaviour>().FirstOrDefault(t => t.Name == typeName);
            if (type == null)
            {
                Debug.LogWarning($"ShadowTan: нет компонента {typeName}, пропущен");
                return;
            }

            if (target.GetComponent(type) == null) target.AddComponent(type);
        }

        static void SetReference(UnityEngine.Object target, string property, UnityEngine.Object value)
        {
            var serialized = new SerializedObject(target);
            var field = serialized.FindProperty(property)
                        ?? throw new InvalidOperationException($"{target.GetType().Name}: нет поля {property}");
            field.objectReferenceValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        static bool HasBone(GameObject go, string name) =>
            go.GetComponentsInChildren<Transform>(true).Any(t => t.name == name);

        static Transform FindBone(GameObject go, string name)
        {
            return go.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name)
                   ?? throw new InvalidOperationException("В модели Guardian нет кости " + name);
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}

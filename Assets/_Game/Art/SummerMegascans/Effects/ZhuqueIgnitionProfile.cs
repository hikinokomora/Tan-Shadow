using UnityEngine;

namespace TanShadow.Summer
{
    [CreateAssetMenu(menuName = "Tan Shadow/Summer/Zhuque Ignition Profile")]
    public sealed class ZhuqueIgnitionProfile : ScriptableObject
    {
        [Tooltip("Доля фазы восстановления: пик свечения, огненный выброс и начало роста хвоста.")]
        [Range(0.31f, 0.5f)] public float peak = 0.48f;
        [Tooltip("По горизонтали — секунды относительно пика, по вертикали — доля яркости.")]
        public AnimationCurve intensity = new AnimationCurve(
            new Keyframe(-0.30f, 0f), new Keyframe(-0.14f, 0.14f), new Keyframe(-0.045f, 0.54f),
            new Keyframe(0f, 1f), new Keyframe(0.065f, 0.96f), new Keyframe(0.20f, 0.52f),
            new Keyframe(0.43f, 0.12f), new Keyframe(0.68f, 0f));

        public Material tailMaterial;
        [ColorUsage(false)] public Color bodyTint = new Color(1f, 0.78f, 0.43f);
        [ColorUsage(false)] public Color tailTint = new Color(1f, 0.43f, 0.24f);
        [Min(0f)] public float bodyNits = 104f;
        [Min(0f)] public float tailNits = 90f;
        [Range(0f, 1f)] public float albedoInfluence = 0.96f;
    }
}

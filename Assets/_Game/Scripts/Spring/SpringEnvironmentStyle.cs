using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace TanShadow.Spring
{
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Tan Shadow/Стиль весенней сцены")]
    public sealed class SpringEnvironmentStyle : MonoBehaviour
    {
        [Header("Мультяшный стиль")]
        [InspectorName("Сила стилизации"), Tooltip("0 сохраняет исходные тона. 1 усиливает художественную палитру и упрощение тонов."), Range(0, 1)]
        [SerializeField] float strength = .72f;
        [InspectorName("Детализация рельефа"), Tooltip("Меньше — спокойнее мелкий рельеф камня и земли."), Range(0, 1)]
        [SerializeField] float textureDetail = .49f;
        [InspectorName("Контраст тонов"), Range(.5f, 1.6f)]
        [SerializeField] float contrast = 1.04f;
        [InspectorName("Яркость (EV)"), Range(-1.5f, 1.5f)]
        [SerializeField] float brightness = .10f;
        [InspectorName("Количество тонов"), Tooltip("Меньше — заметнее деление на светлые и тёмные тона."), Range(3, 8)]
        [SerializeField] int toneLevels = 5;
        [InspectorName("Мягкость переходов"), Range(0, 1)]
        [SerializeField] float edgeSoftness = .74f;
        [InspectorName("Подъём тёмных тонов"), Range(0, .22f)]
        [SerializeField] float shadowLift = .025f;
        [InspectorName("Матовость"), Range(0, 1)]
        [SerializeField] float matte = .68f;

        [Header("Чёткость мультяшного стиля")]
        [InspectorName("Выраженность ступеней"), Tooltip("Усиливает разделение на светлые и тёмные тона."), Range(0, 1)]
        [SerializeField] float bandStrength = .82f;
        [InspectorName("Чёткость текстур скал"), Tooltip("Делает рисунок камня чётче, не усиливая мелкий рельеф."), Range(0, 1)]
        [SerializeField] float textureClarity = .69f;
        [InspectorName("Акцент на складках и трещинах"), Range(0, 1)]
        [SerializeField] float creaseStrength = .48f;

        [Header("Палитра окружения")]
        [InspectorName("Оттенок теней")] [SerializeField] Color shadowTint = Color.white;
        [InspectorName("Оттенок светлых тонов")] [SerializeField] Color lightTint = Color.white;
        [InspectorName("Цвет неба")] [SerializeField] Color skyColor = new Color(.70f, .84f, .97f);
        [SerializeField, HideInInspector] HDAdditionalCameraData sceneCamera;
        [SerializeField, HideInInspector] Color originalSky = new Color(.70f, .84f, .97f);

        [Header("Насыщенность по оттенкам")]
        [Tooltip("1 — исходная насыщенность. 0 — серый цвет. 2 — усиленная насыщенность.")]
        [InspectorName("Общая насыщенность"), Range(0, 2)] [SerializeField] float saturation = 1.07f;
        [InspectorName("Красный"), Range(0, 2)] [SerializeField] float red = 1.05f;
        [InspectorName("Оранжевый"), Range(0, 2)] [SerializeField] float orange = 1.02f;
        [InspectorName("Жёлтый"), Range(0, 2)] [SerializeField] float yellow = 1.04f;
        [InspectorName("Зелёный"), Range(0, 2)] [SerializeField] float green = 1.10f;
        [InspectorName("Бирюзовый"), Range(0, 2)] [SerializeField] float cyan = 1.10f;
        [InspectorName("Синий"), Range(0, 2)] [SerializeField] float blue = 1.08f;
        [InspectorName("Фиолетовый"), Range(0, 2)] [SerializeField] float violet = 1.10f;
        [InspectorName("Розовый"), Range(0, 2)] [SerializeField] float magenta = 1.14f;

        static readonly int Shape = Shader.PropertyToID("_SpringStyleShape");
        static readonly int Tones = Shader.PropertyToID("_SpringStyleTones");
        static readonly int HueA = Shader.PropertyToID("_SpringStyleHueA");
        static readonly int HueB = Shader.PropertyToID("_SpringStyleHueB");
        static readonly int Flags = Shader.PropertyToID("_SpringStyleFlags");
        static readonly int Definition = Shader.PropertyToID("_SpringStyleDefinition");
        static readonly int ShadowTint = Shader.PropertyToID("_SpringStyleShadowTint");
        static readonly int LightTint = Shader.PropertyToID("_SpringStyleLightTint");

        void OnEnable() => Apply();
        void OnDisable()
        {
            Shader.SetGlobalVector(Flags, Vector4.zero);
            if (HasColorBackground) sceneCamera.backgroundColorHDR = originalSky;
        }

        bool HasColorBackground => sceneCamera && sceneCamera.clearColorMode == HDAdditionalCameraData.ClearColorMode.Color;

        void OnValidate()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= Apply;
            UnityEditor.EditorApplication.delayCall += Apply;
#endif
        }

        void Apply()
        {
            if (!this || !isActiveAndEnabled) return;
            Shader.SetGlobalVector(Shape, new Vector4(strength, textureDetail, contrast, brightness));
            Shader.SetGlobalVector(Tones, new Vector4(toneLevels, edgeSoftness, shadowLift, matte));
            Shader.SetGlobalVector(HueA, new Vector4(red, orange, yellow, green));
            Shader.SetGlobalVector(HueB, new Vector4(cyan, blue, violet, magenta));
            Shader.SetGlobalVector(Flags, new Vector4(1, saturation, 0, 0));
            Shader.SetGlobalVector(Definition, new Vector4(bandStrength, textureClarity, creaseStrength, 0f));
            Shader.SetGlobalColor(ShadowTint, shadowTint);
            Shader.SetGlobalColor(LightTint, lightTint);
            if (HasColorBackground) sceneCamera.backgroundColorHDR = skyColor;
        }
    }
}

using ShadowTan.Core.Data;
using UnityEngine;

namespace ShadowTan.Narrative
{
    // Общие настройки экранов «голоса звезды»: звук, тайминги выгорания, цвета, размеры текста.
    // Тайминги текста привязаны к звуку: текст полностью проступил к началу плато громкости
    // и начинает исчезать в конце плато.
    [CreateAssetMenu(menuName = "ShadowTan/Narrative/Star Message Config", fileName = "StarMessageConfig")]
    public sealed class StarMessageConfig : ScriptableObject
    {
        [Header("Звук (играет на каждом сообщении)")]
        public AudioClip sound;
        [Range(0f, 1f)] public float soundVolume = 1f;
        [Tooltip("Начало плато громкости звука, с. К этому моменту текст полностью проступил.")]
        [Min(0f)] public float plateauStart = 1.75f;
        [Tooltip("Конец плато громкости звука, с. С этого момента текст начинает исчезать.")]
        [Min(0f)] public float plateauEnd = 4.85f;

        [Header("Выгорание текста")]
        [Tooltip("Сколько длится проступание текста (заканчивается в plateauStart), с")]
        [Tbd, Min(0.01f)] public float burnInSeconds = 1.5f;
        [Tooltip("Сколько длится исчезновение текста (начинается в plateauEnd), с")]
        [Tbd, Min(0.01f)] public float burnOutSeconds = 1.5f;
        [Tooltip("Сколько тишины выдержать после того, как и текст исчез, и звук доиграл, с")]
        [Tbd, Min(0f)] public float afterSeconds = 0.3f;
        public Material burnMaterial;
        [Tooltip("Частота шума: сколько «пятен» на высоту экрана")]
        [Tbd, Min(0.1f)] public float noiseScale = 9f;
        [Tooltip("Насколько шум рвёт ровный фронт снизу вверх: 0 — ровная линия, 1 — только шум")]
        [Tbd, Range(0f, 1f)] public float noiseAmount = 0.45f;
        [Tbd, Range(0.001f, 0.5f)] public float edgeSoftness = 0.06f;

        [Header("Экран")]
        [Tooltip("Белый экран плавно проявляется поверх чёрного (финал после слайд-шоу), с")]
        [Tbd, Min(0f)] public float paperFadeInSeconds = 1.5f;
        [Tooltip("Смена белого экрана на чёрный между сообщениями, с")]
        [Tbd, Min(0f)] public float paperChangeSeconds = 1.5f;
        [Tooltip("Экран плавно растворяется, открывая сцену, с")]
        [Tbd, Min(0f)] public float revealSeconds = 1.5f;

        [Header("Цвета и размеры")]
        public Color lightPaper = Color.white;
        public Color darkPaper = Color.black;
        [Tooltip("Насколько китайский текст приглушён: доля смешивания цвета текста с цветом фона")]
        [Tbd, Range(0f, 1f)] public float zhMute = 0.45f;
        [Tooltip("Размер основного текста при высоте экрана 1080")]
        [Tbd, Min(1)] public int ruFontSize = 52;
        [Tbd, Min(1)] public int zhFontSize = 30;
        [Tooltip("Расстояние между русским и китайским текстом при высоте экрана 1080")]
        [Tbd, Min(0f)] public float zhGap = 28f;
        [Tbd, Min(0.5f)] public float lineSpacing = 1.25f;

        [Header("Шрифты — общие со слайд-шоу")]
        public SlideshowConfig slideshowConfig;

        public Color PaperColor(StarMessage.Paper paper) => paper == StarMessage.Paper.Light ? lightPaper : darkPaper;
        public Color InkColor(StarMessage.Paper paper) => paper == StarMessage.Paper.Light ? darkPaper : lightPaper;
    }
}

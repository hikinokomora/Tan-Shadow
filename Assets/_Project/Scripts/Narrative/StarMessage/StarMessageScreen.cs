using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ShadowTan.Narrative
{
    // Экран «голоса звезды»: однотонный фон и текст по центру, который выгорает снизу вверх по шуму.
    // Живёт между сценами и рисуется поверх заливки-загрузки (LoadingCover).
    // Сам ничего не грузит: им пользуются LoadingCover (сообщение перед открытием сцены) и SlideshowPlayer (финал).
    public sealed class StarMessageScreen : MonoBehaviour
    {
        private const int SortingOrder = 32001; // над LoadingCover
        private const float ReferenceHeight = 1080f;

        private static StarMessageScreen instance;

        private StarMessageConfig config;
        private Image paper;
        private RectTransform block;
        private Text textRu;
        private Text textZh;
        private LayoutElement gap;
        private Material material;
        private AudioSource audioSource;

        public static StarMessageScreen Ensure(StarMessageConfig config)
        {
            if (instance == null)
            {
                var go = new GameObject("StarMessageScreen");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<StarMessageScreen>();
                instance.Build();
            }
            instance.Apply(config);
            return instance;
        }

        // Показать сообщения подряд. Если экран ещё прозрачный — фон первого сообщения плавно проявляется.
        // Если цвет фона следующего сообщения другой — фон плавно меняется.
        public IEnumerator PlaySequence(IReadOnlyList<StarMessage> messages)
        {
            for (int i = 0; i < messages.Count; i++)
            {
                if (messages[i] == null) continue;
                float seconds = paper.enabled ? config.paperChangeSeconds : config.paperFadeInSeconds;
                yield return FadePaper(config.PaperColor(messages[i].paper), seconds);
                yield return Play(messages[i]);
            }
        }

        // Фон экрана плавно переходит к цвету color (из прозрачного — проявляется).
        public IEnumerator FadePaper(Color color, float seconds)
        {
            Color from = paper.color;
            if (!paper.enabled) { from = color; from.a = 0f; }
            if (from == color) { SetPaper(color); yield break; }
            paper.enabled = true;
            for (float t = 0f; t < seconds; t += Time.unscaledDeltaTime)
            {
                SetPaper(Color.Lerp(from, color, Mathf.SmoothStep(0f, 1f, t / seconds)));
                yield return null;
            }
            SetPaper(color);
        }

        public void SetPaper(Color color)
        {
            paper.color = color;
            paper.enabled = color.a > 0f;
        }

        public void Hide()
        {
            SetPaper(Color.clear);
            SetBurn(0f, 0f);
        }

        // Одно сообщение: звук, текст проступает к началу плато громкости, исчезает с его концом.
        public IEnumerator Play(StarMessage message)
        {
            SetPaper(config.PaperColor(message.paper));
            Fill(message);
            SetBurn(0f, 0f);

            // Время считаем по аудиочасам: звук и текст не разъедутся даже после подвисания кадра.
            double start = AudioSettings.dspTime + 0.05;
            float soundLength = 0f;
            if (config.sound != null)
            {
                audioSource.clip = config.sound;
                audioSource.volume = config.soundVolume;
                audioSource.PlayScheduled(start);
                soundLength = config.sound.length;
            }

            float inStart = Mathf.Max(0f, config.plateauStart - config.burnInSeconds);
            float inEnd = config.plateauStart;
            float outStart = Mathf.Max(config.plateauEnd, inEnd);
            float outEnd = outStart + config.burnOutSeconds;
            float end = Mathf.Max(outEnd, soundLength) + config.afterSeconds;

            float now;
            do
            {
                now = (float)(AudioSettings.dspTime - start);
                float reveal = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(inStart, inEnd, now));
                float erase = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(outStart, outEnd, now));
                SetBurn(reveal, erase);
                yield return null;
            } while (now < end);

            SetBurn(1f, 1f);
        }

        private void Build()
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = SortingOrder;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, ReferenceHeight);
            scaler.matchWidthOrHeight = 1f;

            audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f;
            audioSource.ignoreListenerPause = true;

            paper = NewChild<Image>("Paper", transform);
            Stretch(paper.rectTransform);
            paper.raycastTarget = false;

            // Блок по центру: русский текст, отступ, китайский. Высота блока — по содержимому.
            var blockGo = new GameObject("Block", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            blockGo.transform.SetParent(transform, false);
            block = (RectTransform)blockGo.transform;
            block.anchorMin = new Vector2(0f, 0.5f);
            block.anchorMax = new Vector2(1f, 0.5f);
            block.pivot = new Vector2(0.5f, 0.5f);
            block.sizeDelta = Vector2.zero;
            var layout = blockGo.GetComponent<VerticalLayoutGroup>();
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.padding = new RectOffset(80, 80, 0, 0);
            blockGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            textRu = NewText("Ru", block);
            gap = new GameObject("Gap", typeof(RectTransform), typeof(LayoutElement)).GetComponent<LayoutElement>();
            gap.transform.SetParent(block, false);
            textZh = NewText("Zh", block);

            Hide();
        }

        private void Apply(StarMessageConfig newConfig)
        {
            config = newConfig;
            if (material == null || material.shader != config.burnMaterial.shader)
            {
                if (material != null) Destroy(material);
                material = new Material(config.burnMaterial) { hideFlags = HideFlags.HideAndDontSave };
                textRu.material = material;
                textZh.material = material;
            }
            material.SetFloat("_NoiseScale", config.noiseScale);
            material.SetFloat("_NoiseAmount", config.noiseAmount);
            material.SetFloat("_Edge", config.edgeSoftness);

            textRu.font = config.slideshowConfig.RuFont();
            textZh.font = config.slideshowConfig.ZhFont();
            textRu.fontSize = config.ruFontSize;
            textZh.fontSize = config.zhFontSize;
            textRu.lineSpacing = textZh.lineSpacing = config.lineSpacing;
            gap.minHeight = gap.preferredHeight = config.zhGap;
        }

        private void Fill(StarMessage message)
        {
            Color ink = config.InkColor(message.paper);
            textRu.text = message.textRu;
            textRu.color = ink;
            textZh.text = message.textZh;
            textZh.color = Color.Lerp(ink, config.PaperColor(message.paper), config.zhMute);
            bool hasZh = !string.IsNullOrEmpty(message.textZh);
            textZh.gameObject.SetActive(hasZh);
            gap.gameObject.SetActive(hasZh);

            // Полоса выгорания — весь блок целиком, чтобы китайский текст горел вместе с русским, а не отдельно.
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(block);
            var corners = new Vector3[4];
            block.GetWorldCorners(corners); // у оверлей-канваса мировые координаты — пиксели экрана
            material.SetFloat("_BandBottom", corners[0].y);
            material.SetFloat("_BandTop", corners[1].y);
        }

        private void SetBurn(float reveal, float erase)
        {
            if (material == null) return;
            material.SetFloat("_Reveal", reveal);
            material.SetFloat("_Erase", erase);
            textRu.enabled = textZh.enabled = reveal > 0f && erase < 1f;
        }

        private Text NewText(string name, Transform parent)
        {
            var text = NewChild<Text>(name, parent);
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        private static T NewChild<T>(string name, Transform parent) where T : Component
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(T));
            go.transform.SetParent(parent, false);
            return go.GetComponent<T>();
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        private void OnDestroy()
        {
            if (material != null) Destroy(material);
        }
    }
}

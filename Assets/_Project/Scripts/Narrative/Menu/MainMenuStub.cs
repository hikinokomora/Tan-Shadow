using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ShadowTan.Narrative
{
    // ЗАГЛУШКА главного меню, пока нет настоящего (ARCHITECTURE.md §8, MainMenuScreen).
    // Чёрный экран, название и две кнопки. «Новая игра» грузит первую сцену под белой заливкой;
    // первое сообщение «голоса звезды» лежит в самой первой сцене (StarMessageOnEnter).
    // Интерфейс строится кодом, чтобы заглушку было легко выбросить целиком.
    public sealed class MainMenuStub : MonoBehaviour
    {
        [SerializeField] private string firstScene = "Slideshow_Qinglong";
        [SerializeField] private LoadingCoverConfig loadingConfig;
        [SerializeField] private SlideshowConfig fonts;

        [Header("Тексты")]
        [SerializeField] private string title = "ShadowTan";
        [SerializeField] private string subtitle = "главное меню — заглушка";
        [SerializeField] private string newGameRu = "Новая игра";
        [SerializeField] private string newGameZh = "新游戏";
        [SerializeField] private string quitRu = "Выход";
        [SerializeField] private string quitZh = "退出";

        private bool starting;

        private void Start() => Build();

        private void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) NewGame();
        }

        private void NewGame()
        {
            if (starting || LoadingCover.IsCovering) return;
            if (!Application.CanStreamedLevelBeLoaded(firstScene))
            {
                Debug.LogWarning($"[MainMenu] Сцена «{firstScene}» не в Build Profiles.", this);
                return;
            }
            starting = true;
            LoadingCover.LoadScene(firstScene, LoadingCover.Kind.Yang, loadingConfig);
        }

        private static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private void Build()
        {
            var canvasGo = new GameObject("MainMenuCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            canvasGo.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;

            var bg = NewChild<Image>("Background", canvasGo.transform);
            bg.color = Color.black;
            Place(bg.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            var ru = fonts.RuFont();
            var zh = fonts.ZhFont();
            Label(canvasGo.transform, title, ru, 84, Color.white, new Vector2(0f, 220f));
            Label(canvasGo.transform, subtitle, ru, 26, new Color(0.5f, 0.5f, 0.5f), new Vector2(0f, 140f));

            MenuButton(canvasGo.transform, newGameRu, newGameZh, ru, zh, new Vector2(0f, -40f), NewGame);
            MenuButton(canvasGo.transform, quitRu, quitZh, ru, zh, new Vector2(0f, -170f), Quit);
        }

        private static void MenuButton(Transform parent, string textRu, string textZh, Font ru, Font zh, Vector2 pos, UnityEngine.Events.UnityAction onClick)
        {
            var image = NewChild<Image>("Button_" + textRu, parent);
            image.color = new Color(1f, 1f, 1f, 0.06f);
            Place(image.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, new Vector2(420f, 100f));
            var button = image.gameObject.AddComponent<Button>();
            var colors = button.colors;
            colors.highlightedColor = new Color(1f, 1f, 1f, 3f);
            colors.pressedColor = new Color(1f, 1f, 1f, 2f);
            button.colors = colors;
            button.onClick.AddListener(onClick);

            Label(image.transform, textRu, ru, 40, Color.white, new Vector2(0f, 14f));
            Label(image.transform, textZh, zh, 22, new Color(0.6f, 0.6f, 0.6f), new Vector2(0f, -28f));
        }

        private static void Label(Transform parent, string text, Font font, int size, Color color, Vector2 pos)
        {
            var label = NewChild<Text>("Label", parent);
            label.text = text;
            label.font = font;
            label.fontSize = size;
            label.color = color;
            label.alignment = TextAnchor.MiddleCenter;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
            Place(label.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, new Vector2(1200f, size * 1.5f));
        }

        private static T NewChild<T>(string name, Transform parent) where T : Component
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(T));
            go.transform.SetParent(parent, false);
            return go.GetComponent<T>();
        }

        private static void Place(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }
    }
}

using System.Collections;
using UnityEngine;

namespace ShadowTan.Narrative
{
    // Положить в сцену, которая должна начаться с «голоса звезды» (космос, первое слайд-шоу).
    // Сцена грузится под белой заливкой → точка гаснет → проступает текст, висит, исчезает → экран плавно открывает сцену.
    // Всё, что ждёт LoadingCover.IsCovering (SpaceHub, SlideshowPlayer), стартует после сообщения.
    public sealed class StarMessageOnEnter : MonoBehaviour
    {
        [SerializeField] private StarMessage message;
        [SerializeField] private StarMessageConfig config;
        [SerializeField] private LoadingCoverConfig loadingConfig;

        private void Awake()
        {
            if (message == null || config == null || loadingConfig == null)
            {
                Debug.LogWarning("[StarMessage] Не заданы сообщение или конфиги — сцена откроется без сообщения.", this);
                return;
            }
            LoadingCover.HoldBeforeReveal(Show(), config.revealSeconds, loadingConfig);
        }

        private IEnumerator Show()
        {
            var screen = StarMessageScreen.Ensure(config);
            yield return screen.Play(message);
            // Под экраном та же белая заливка: прячем его мгновенно, плавно уходит уже заливка.
            screen.Hide();
        }
    }
}

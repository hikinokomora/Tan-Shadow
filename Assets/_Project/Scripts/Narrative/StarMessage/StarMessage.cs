using UnityEngine;

namespace ShadowTan.Narrative
{
    // Одно сообщение «голоса звезды»: строки на однотонном экране. Все строки видны одновременно, друг под другом.
    [CreateAssetMenu(menuName = "ShadowTan/Narrative/Star Message", fileName = "StarMessage_")]
    public sealed class StarMessage : ScriptableObject
    {
        public enum Paper
        {
            Light, // белый экран, чёрный текст
            Dark,  // чёрный экран, белый текст
        }

        public Paper paper = Paper.Light;

        [Tooltip("Основной текст. Каждая строка — с новой строки.")]
        [TextArea(2, 6)] public string textRu;

        [Tooltip("Китайский текст под основным, мельче и приглушённее.")]
        [TextArea(2, 6)] public string textZh;
    }
}

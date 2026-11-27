using System;
using System.Threading.Tasks;

namespace AutoKassa.Services
{
    public enum ToastType { Delete, Success, Error, Info }

    public class ToastItem
    {
        public string Id { get; } = Guid.NewGuid().ToString();
        public string Message { get; set; } = "";
        public ToastType Type { get; set; } = ToastType.Info;
        public Func<Task>? UndoAction { get; set; }
        public bool HasUndo => UndoAction != null;

        /// <summary>
        /// Кнопка действия (например «Открыть»)
        /// </summary>
        public Func<Task>? ActionCallback { get; set; }
        public string? ActionText { get; set; }
        public bool HasAction => ActionCallback != null;
    }
}

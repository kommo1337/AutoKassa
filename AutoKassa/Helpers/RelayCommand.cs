using System.Windows.Input;

namespace AutoKassa.Helpers
{
    public class RelayCommand : ICommand
    {
        private readonly Action<object> _execute;
        private readonly Predicate<object> _canExecute;
        private EventHandler _canExecuteChanged;

        /// <summary>
        /// Конструктор команды
        /// </summary>
        /// <param name="execute">Действие, выполняемое командой</param>
        /// <param name="canExecute">Условие, при котором команда может выполняться</param>
        public RelayCommand(Action<object> execute, Predicate<object> canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        /// <summary>
        /// Событие изменения возможности выполнения команды
        /// </summary>
        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; _canExecuteChanged += value; }
            remove { CommandManager.RequerySuggested -= value; _canExecuteChanged -= value; }
        }

        /// <summary>
        /// Проверка возможности выполнения команды
        /// </summary>
        public bool CanExecute(object parameter)
        {
            return _canExecute == null || _canExecute(parameter);
        }

        /// <summary>
        /// Выполнение команды
        /// </summary>
        public void Execute(object parameter)
        {
            _execute(parameter);
        }

        /// <summary>
        /// Принудительное обновление состояния CanExecute только этой команды
        /// </summary>
        public void RaiseCanExecuteChanged()
        {
            _canExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Типизированная версия RelayCommand
    /// </summary>
    public class RelayCommand<T> : ICommand
    {
        private readonly Action<T> _execute;
        private readonly Predicate<T> _canExecute;
        private EventHandler _canExecuteChanged;

        public RelayCommand(Action<T> execute, Predicate<T> canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; _canExecuteChanged += value; }
            remove { CommandManager.RequerySuggested -= value; _canExecuteChanged -= value; }
        }

        public bool CanExecute(object parameter)
        {
            return TryGetParameterValue(parameter, out var value)
                && (_canExecute == null || _canExecute(value));
        }

        public void Execute(object parameter)
        {
            if (CanExecute(parameter) && TryGetParameterValue(parameter, out var value))
                _execute(value);
        }

        private static bool TryGetParameterValue(object parameter, out T value)
        {
            if (parameter == null && default(T) == null)
            {
                value = default;
                return true;
            }

            if (parameter is T typed)
            {
                value = typed;
                return true;
            }

            value = default;
            return false;
        }

        /// <summary>
        /// Принудительное обновление состояния CanExecute только этой команды
        /// </summary>
        public void RaiseCanExecuteChanged()
        {
            _canExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

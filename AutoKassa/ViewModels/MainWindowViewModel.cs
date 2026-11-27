using AutoKassa.Helpers;
using AutoKassa.Services;
using System.Windows.Input;

namespace AutoKassa.ViewModels
{
    /// <summary>
    /// ViewModel главного окна приложения
    /// </summary>
    public class MainWindowViewModel : ViewModelBase
    {
        private readonly INavigationService _navigationService;
        private readonly ILockService _lockService;
        private string _title = "АвтоКасса";

        public MainWindowViewModel(
            INavigationService navigationService,
            ILockService lockService)
        {
            _navigationService = navigationService;
            _lockService = lockService;

            // Подписка на изменение текущего View
            _navigationService.CurrentViewChanged += OnCurrentViewChanged;

            // Команды навигации
            NavigateToDashboardCommand = new RelayCommand(_ => NavigateToDashboard());
            NavigateToTransactionsCommand = new RelayCommand(_ => NavigateToTransactions());
            NavigateToReportsCommand = new RelayCommand(_ => NavigateToReports());
            NavigateToCategoriesCommand = new RelayCommand(_ => NavigateToCategories());
            NavigateToDebtsCommand = new RelayCommand(_ => NavigateToDebts());
            NavigateToCreditCardsCommand = new RelayCommand(_ => NavigateToCreditCards());
            NavigateToReconciliationCommand = new RelayCommand(_ => NavigateToReconciliation());
            NavigateToSettingsCommand = new RelayCommand(_ => NavigateToSettings());

            // Команда блокировки
            LockCommand = new RelayCommand(_ => Lock());

            // Запускаем таймер автоблокировки
            _lockService.StartAutoLockTimer();

            // Навигация на главную страницу при старте
            NavigateToDashboard();
        }

        #region Свойства

        /// <summary>
        /// Заголовок окна
        /// </summary>
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        /// <summary>
        /// Текущий отображаемый ViewModel
        /// </summary>
        public ViewModelBase CurrentView => _navigationService.CurrentView;

        /// <summary>
        /// Активна ли страница "Главная"
        /// </summary>
        public bool IsDashboardActive => CurrentView is DashboardViewModel;

        /// <summary>
        /// Активна ли страница "Операции"
        /// </summary>
        public bool IsTransactionsActive => CurrentView is TransactionsViewModel;

        /// <summary>
        /// Активна ли страница "Отчеты"
        /// </summary>
        public bool IsReportsActive => CurrentView is ReportsViewModel;

        /// <summary>
        /// Активна ли страница "Категории"
        /// </summary>
        public bool IsCategoriesActive => CurrentView is CategoriesViewModel;

        /// <summary>
        /// Активна ли страница "Долги"
        /// </summary>
        public bool IsDebtsActive => CurrentView is DebtsViewModel;

        /// <summary>
        /// Активна ли страница "Настройки"
        /// </summary>
        public bool IsSettingsActive => CurrentView is SettingsViewModel;

        /// <summary>
        /// Активна ли страница "Кредитные карты"
        /// </summary>
        public bool IsCreditCardsActive => CurrentView is CreditCardsViewModel;

        /// <summary>
        /// Активна ли страница "Сверка кассы"
        /// </summary>
        public bool IsReconciliationActive => CurrentView is ReconciliationViewModel;

        #endregion

        #region Команды

        public ICommand NavigateToDashboardCommand { get; }
        public ICommand NavigateToTransactionsCommand { get; }
        public ICommand NavigateToReportsCommand { get; }
        public ICommand NavigateToCategoriesCommand { get; }
        public ICommand NavigateToDebtsCommand { get; }
        public ICommand NavigateToCreditCardsCommand { get; }
        public ICommand NavigateToReconciliationCommand { get; }
        public ICommand NavigateToSettingsCommand { get; }
        public ICommand LockCommand { get; }

        #endregion

        #region Методы навигации

        private void NavigateToDashboard()
        {
            _navigationService.NavigateTo<DashboardViewModel>();
        }

        private void NavigateToTransactions()
        {
            _navigationService.NavigateTo<TransactionsViewModel>();
        }

        private void NavigateToReports()
        {
            _navigationService.NavigateTo<ReportsViewModel>();
        }

        private void NavigateToCategories()
        {
            _navigationService.NavigateTo<CategoriesViewModel>();
        }

        private void NavigateToDebts()
        {
            _navigationService.NavigateTo<DebtsViewModel>();
        }

        private void NavigateToCreditCards()
        {
            _navigationService.NavigateTo<CreditCardsViewModel>();
        }

        private void NavigateToReconciliation()
        {
            _navigationService.NavigateTo<ReconciliationViewModel>();
        }

        private void NavigateToSettings()
        {
            _navigationService.NavigateTo<SettingsViewModel>();
        }

        #endregion

        #region Блокировка

        // Троттлинг сброса таймера автоблокировки, чтобы не дёргать
        // DispatcherTimer на каждое событие ввода
        private static readonly TimeSpan ActivityResetInterval = TimeSpan.FromSeconds(15);
        private DateTime _lastActivityReset = DateTime.MinValue;

        private void Lock()
        {
            _lockService.Lock();
        }

        /// <summary>
        /// Пользователь проявил активность (ввод с клавиатуры/мыши) —
        /// сбросить таймер автоблокировки. Вызывается из MainWindow.
        /// </summary>
        public void NotifyUserActivity()
        {
            var now = DateTime.Now;
            if (now - _lastActivityReset < ActivityResetInterval)
                return;

            _lastActivityReset = now;
            _lockService.ResetAutoLockTimer();
        }

        #endregion

        #region Обработчики событий

        private void OnCurrentViewChanged()
        {
            OnPropertyChanged(nameof(CurrentView));
            OnPropertyChanged(nameof(IsDashboardActive));
            OnPropertyChanged(nameof(IsTransactionsActive));
            OnPropertyChanged(nameof(IsReportsActive));
            OnPropertyChanged(nameof(IsCategoriesActive));
            OnPropertyChanged(nameof(IsDebtsActive));
            OnPropertyChanged(nameof(IsCreditCardsActive));
            OnPropertyChanged(nameof(IsReconciliationActive));
            OnPropertyChanged(nameof(IsSettingsActive));
        }

        #endregion

        protected override void OnDispose()
        {
            _navigationService.CurrentViewChanged -= OnCurrentViewChanged;
        }
    }
}

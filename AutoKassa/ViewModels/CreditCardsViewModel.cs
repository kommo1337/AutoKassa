using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Services;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace AutoKassa.ViewModels
{
    /// <summary>
    /// Элемент списка кредитных карт с рассчитанными метриками
    /// </summary>
    public class CreditCardListItemViewModel : ViewModelBase
    {
        public CreditCard Card { get; }

        private decimal _currentDebt;
        private decimal _availableLimit;
        private decimal _minimumPayment;
        private DateTime? _nextPaymentDate;

        public CreditCardListItemViewModel(CreditCard card)
        {
            Card = card;
        }

        public decimal CurrentDebt
        {
            get => _currentDebt;
            set { if (SetProperty(ref _currentDebt, value)) OnPropertyChanged(nameof(CurrentDebtFormatted)); }
        }

        public string CurrentDebtFormatted => $"{_currentDebt:N2} ₽";

        public decimal AvailableLimit
        {
            get => _availableLimit;
            set { if (SetProperty(ref _availableLimit, value)) OnPropertyChanged(nameof(AvailableLimitFormatted)); }
        }

        public string AvailableLimitFormatted => $"{_availableLimit:N2} ₽";

        public decimal MinimumPayment
        {
            get => _minimumPayment;
            set { if (SetProperty(ref _minimumPayment, value)) OnPropertyChanged(nameof(MinimumPaymentFormatted)); }
        }

        public string MinimumPaymentFormatted => $"{_minimumPayment:N2} ₽";

        public string InterestRateFormatted => $"{Card.InterestRate:N1}%";

        public DateTime? NextPaymentDate
        {
            get => _nextPaymentDate;
            set { if (SetProperty(ref _nextPaymentDate, value)) OnPropertyChanged(nameof(NextPaymentDateFormatted)); }
        }

        private static readonly CultureInfo RuCulture = new("ru-RU");
        public string NextPaymentDateFormatted =>
            _nextPaymentDate.HasValue ? _nextPaymentDate.Value.ToString("d MMMM", RuCulture) : "—";
    }

    /// <summary>
    /// ViewModel экрана кредитных карт
    /// </summary>
    public class CreditCardsViewModel : ViewModelBase, INavigationAware, IPageViewModel
    {
        private readonly ICreditCardService _creditCardService;
        private readonly IDialogService _dialogService;
        private readonly IToastNotificationService _toastService;
        private readonly IDataChangeService _dataChangeService;

        private bool _isInitialized;
        private bool _needsRefresh;

        private ObservableCollection<CreditCardListItemViewModel> _creditCardItems;
        private CreditCardListItemViewModel _selectedCardItem;
        private bool _isLoading;
        private bool _isModalOpen;
        private CreditCardEditViewModel _editViewModel;
        private bool _isRepaymentModalOpen;
        private CreditCardRepaymentViewModel _repaymentViewModel;

        private decimal _totalLimit;
        private decimal _totalDebt;
        private decimal _totalAvailable;
        private DateTime? _nearestPaymentDate;
        private decimal _nearestPaymentAmount;
        private ObservableCollection<CreditCardPurchase> _selectedCardPurchases;
        private string _purchasesTruncationNote;
        private int _purchasesGeneration;

        private static readonly CultureInfo RuCulture = new("ru-RU");

        public CreditCardsViewModel(
            ICreditCardService creditCardService,
            IDialogService dialogService,
            IToastNotificationService toastService,
            IDataChangeService dataChangeService)
        {
            _creditCardService = creditCardService;
            _dialogService = dialogService;
            _toastService = toastService;
            _dataChangeService = dataChangeService;

            CreditCardItems = new ObservableCollection<CreditCardListItemViewModel>();
            SelectedCardPurchases = new ObservableCollection<CreditCardPurchase>();

            LoadCommand = new AsyncRelayCommand(LoadCardsAsync);
            AddCommand = new RelayCommand(_ => OpenAddCard());
            EditCommand = new RelayCommand(_ => OpenEditCard(), _ => SelectedCardItem != null);
            DeleteCommand = new AsyncRelayCommand(DeleteCardAsync, () => SelectedCardItem != null);
            RepayCommand = new RelayCommand(_ => OpenRepayCard(), _ => SelectedCardItem != null && SelectedCardItem.CurrentDebt > 0);

            _dataChangeService.DataChanged += OnDataChanged;
        }

        public void OnNavigatedTo()
        {
            if (!_isInitialized || _needsRefresh)
            {
                _needsRefresh = false;
                _isInitialized = true;
                RunAsync(LoadCardsAsync);
            }
        }

        public void OnNavigatedFrom() { }

        private void OnDataChanged()
        {
            _needsRefresh = true;
        }

        #region Свойства

        public ObservableCollection<CreditCardListItemViewModel> CreditCardItems
        {
            get => _creditCardItems;
            set => SetProperty(ref _creditCardItems, value);
        }

        public CreditCardListItemViewModel SelectedCardItem
        {
            get => _selectedCardItem;
            set
            {
                if (SetProperty(ref _selectedCardItem, value))
                {
                    RunAsync(LoadSelectedCardPurchasesAsync);
                    (EditCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    (DeleteCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                    (RepayCommand as RelayCommand)?.RaiseCanExecuteChanged();
                }
            }
        }

        public ObservableCollection<CreditCardPurchase> SelectedCardPurchases
        {
            get => _selectedCardPurchases;
            set => SetProperty(ref _selectedCardPurchases, value);
        }

        /// <summary>
        /// Текст пометки об усечении истории покупок лимитом (null — история полная)
        /// </summary>
        public string PurchasesTruncationNote
        {
            get => _purchasesTruncationNote;
            set
            {
                if (SetProperty(ref _purchasesTruncationNote, value))
                    OnPropertyChanged(nameof(IsPurchasesTruncated));
            }
        }

        /// <summary>
        /// История покупок усечена лимитом: показаны не все покупки
        /// </summary>
        public bool IsPurchasesTruncated => !string.IsNullOrEmpty(_purchasesTruncationNote);

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public bool IsModalOpen
        {
            get => _isModalOpen;
            set => SetProperty(ref _isModalOpen, value);
        }

        public CreditCardEditViewModel EditViewModel
        {
            get => _editViewModel;
            set => SetProperty(ref _editViewModel, value);
        }

        public bool IsRepaymentModalOpen
        {
            get => _isRepaymentModalOpen;
            set => SetProperty(ref _isRepaymentModalOpen, value);
        }

        public CreditCardRepaymentViewModel RepaymentViewModel
        {
            get => _repaymentViewModel;
            set => SetProperty(ref _repaymentViewModel, value);
        }

        public decimal TotalLimit
        {
            get => _totalLimit;
            set { if (SetProperty(ref _totalLimit, value)) OnPropertyChanged(nameof(TotalLimitFormatted)); }
        }

        public string TotalLimitFormatted => $"{_totalLimit:N2} ₽";

        public decimal TotalDebt
        {
            get => _totalDebt;
            set { if (SetProperty(ref _totalDebt, value)) OnPropertyChanged(nameof(TotalDebtFormatted)); }
        }

        public string TotalDebtFormatted => $"{_totalDebt:N2} ₽";

        public decimal TotalAvailable
        {
            get => _totalAvailable;
            set { if (SetProperty(ref _totalAvailable, value)) OnPropertyChanged(nameof(TotalAvailableFormatted)); }
        }

        public string TotalAvailableFormatted => $"{_totalAvailable:N2} ₽";

        public DateTime? NearestPaymentDate
        {
            get => _nearestPaymentDate;
            set { if (SetProperty(ref _nearestPaymentDate, value)) OnPropertyChanged(nameof(NearestPaymentDateFormatted)); }
        }

        public string NearestPaymentDateFormatted =>
            _nearestPaymentDate.HasValue ? _nearestPaymentDate.Value.ToString("d MMMM", RuCulture) : "—";

        public decimal NearestPaymentAmount
        {
            get => _nearestPaymentAmount;
            set { if (SetProperty(ref _nearestPaymentAmount, value)) OnPropertyChanged(nameof(NearestPaymentAmountFormatted)); }
        }

        public string NearestPaymentAmountFormatted => $"{_nearestPaymentAmount:N2} ₽";

        public bool HasCards => CreditCardItems.Count > 0;

        #endregion

        #region Команды

        public ICommand LoadCommand { get; }
        public ICommand AddCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand RepayCommand { get; }

        #endregion

        #region Методы

        private async Task LoadCardsAsync()
        {
            try
            {
                IsLoading = true;

                // Метрики по всем картам загружаются одним пакетом, без N+1
                var metrics = await _creditCardService.GetCardsMetricsAsync();

                var items = metrics.Select(m => new CreditCardListItemViewModel(m.Card)
                {
                    CurrentDebt = m.CurrentDebt,
                    AvailableLimit = m.AvailableLimit,
                    MinimumPayment = m.MinimumPayment,
                    NextPaymentDate = m.NextPaymentDate
                }).ToList();

                CreditCardItems = new ObservableCollection<CreditCardListItemViewModel>(items);
                OnPropertyChanged(nameof(HasCards));

                CalculateTotals();

                if (_selectedCardItem != null)
                {
                    var updated = CreditCardItems.FirstOrDefault(i => i.Card.Id == _selectedCardItem.Card.Id);
                    SelectedCardItem = updated;
                }

                (RepayCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ошибка загрузки кредитных карт");
                _dialogService.ShowError("Не удалось загрузить карты. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void CalculateTotals()
        {
            decimal totalLimit = 0;
            decimal totalDebt = 0;
            decimal totalAvailable = 0;
            DateTime? nearestDate = null;
            decimal nearestAmount = 0;

            foreach (var item in CreditCardItems)
            {
                totalLimit += item.Card.Limit;
                totalDebt += item.CurrentDebt;
                totalAvailable += item.AvailableLimit;

                if (item.NextPaymentDate.HasValue && item.CurrentDebt > 0)
                {
                    if (!nearestDate.HasValue || item.NextPaymentDate.Value < nearestDate.Value)
                    {
                        nearestDate = item.NextPaymentDate.Value;
                        nearestAmount = item.MinimumPayment;
                    }
                }
            }

            TotalLimit = totalLimit;
            TotalDebt = totalDebt;
            TotalAvailable = totalAvailable;
            NearestPaymentDate = nearestDate;
            NearestPaymentAmount = nearestAmount;
        }

        private async Task LoadSelectedCardPurchasesAsync()
        {
            var generation = Interlocked.Increment(ref _purchasesGeneration);
            SelectedCardPurchases = new ObservableCollection<CreditCardPurchase>();
            PurchasesTruncationNote = null;

            var selectedCard = _selectedCardItem;
            if (selectedCard == null) return;

            try
            {
                var cardId = selectedCard.Card.Id;
                var totalCount = await _creditCardService.GetCardPurchasesCountAsync(cardId);
                if (generation != _purchasesGeneration || _selectedCardItem?.Card.Id != cardId) return;

                var card = await _creditCardService.GetCardWithPurchasesAsync(cardId);
                if (generation != _purchasesGeneration || _selectedCardItem?.Card.Id != cardId) return;
                if (card?.Purchases == null) return;

                var purchases = card.Purchases.OrderByDescending(p => p.PurchaseDate).ToList();
                SelectedCardPurchases = new ObservableCollection<CreditCardPurchase>(purchases);

                if (totalCount > purchases.Count)
                    PurchasesTruncationNote = $"Показаны последние {purchases.Count} из {totalCount} покупок";
            }
            catch (Exception ex)
            {
                if (generation != _purchasesGeneration) return;
                Serilog.Log.Error(ex, "Ошибка загрузки покупок по карте");
                _dialogService.ShowError("Не удалось загрузить покупки. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
        }

        private void OpenAddCard()
        {
            var vm = new CreditCardEditViewModel(_creditCardService, _dialogService, _toastService);
            vm.InitializeForAdd();
            vm.OnSaved = async () =>
            {
                CloseEditModal();
                await LoadCardsAsync();
                _dataChangeService?.NotifyDataChanged();
            };
            vm.OnCancelled = () => CloseEditModal();
            EditViewModel = vm;
            IsModalOpen = true;
        }

        private void OpenEditCard()
        {
            if (_selectedCardItem == null) return;

            var vm = new CreditCardEditViewModel(_creditCardService, _dialogService, _toastService);
            vm.InitializeForEdit(_selectedCardItem.Card);
            vm.OnSaved = async () =>
            {
                CloseEditModal();
                await LoadCardsAsync();
                _dataChangeService?.NotifyDataChanged();
            };
            vm.OnCancelled = () => CloseEditModal();
            EditViewModel = vm;
            IsModalOpen = true;
        }

        private void OpenRepayCard()
        {
            if (_selectedCardItem == null) return;

            var vm = new CreditCardRepaymentViewModel(_creditCardService, _dialogService, _toastService, _dataChangeService);
            vm.OnSaved = async () =>
            {
                CloseRepaymentModal();
                await LoadCardsAsync();
                await LoadSelectedCardPurchasesAsync();
                _dataChangeService?.NotifyDataChanged();
            };
            vm.OnCancelled = () => CloseRepaymentModal();
            RepaymentViewModel = vm;
            IsRepaymentModalOpen = true;
            RunAsync(async () => await vm.InitializeAsync(_selectedCardItem.Card));
        }

        /// <summary>
        /// Закрыть модальное окно карты: ViewModel освобождается и обнуляется,
        /// чтобы её представление пересоздавалось при следующем открытии.
        /// </summary>
        private void CloseEditModal()
        {
            IsModalOpen = false;
            (_editViewModel as IDisposable)?.Dispose();
            EditViewModel = null;
        }

        /// <summary>
        /// Закрыть модальное окно погашения: ViewModel освобождается и обнуляется.
        /// </summary>
        private void CloseRepaymentModal()
        {
            IsRepaymentModalOpen = false;
            (_repaymentViewModel as IDisposable)?.Dispose();
            RepaymentViewModel = null;
        }

        private async Task DeleteCardAsync()
        {
            if (_selectedCardItem == null) return;

            var card = _selectedCardItem.Card;
            if (!_dialogService.ShowConfirmation($"Деактивировать карту «{card.Name}»?", "Подтверждение"))
                return;

            try
            {
                await _creditCardService.DeleteAsync(card.Id);
                await LoadCardsAsync();
                _dataChangeService?.NotifyDataChanged();
                _toastService.ShowInfo($"Карта «{card.Name}» деактивирована");
            }
            catch (InvalidOperationException ex)
            {
                // Бизнес-правило из сервиса — текст уже понятен пользователю
                _dialogService.ShowError(ex.Message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ошибка удаления кредитной карты {CreditCardId}", card.Id);
                _dialogService.ShowError("Не удалось удалить карту. Попробуйте ещё раз. Подробности — в файле журнала (папка logs).");
            }
        }

        #endregion

        protected override void OnDispose()
        {
            Interlocked.Increment(ref _purchasesGeneration);
            _dataChangeService.DataChanged -= OnDataChanged;
            (_editViewModel as IDisposable)?.Dispose();
            (_repaymentViewModel as IDisposable)?.Dispose();
            base.OnDispose();
        }
    }
}

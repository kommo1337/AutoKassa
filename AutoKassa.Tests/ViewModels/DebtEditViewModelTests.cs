using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class DebtEditViewModelTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly TransactionService _transactionService;
    private readonly CategoryService _categoryService;
    private readonly CounterpartyService _counterpartyService;
    private readonly FakeDialogService _dialog = new() { ConfirmationResult = true };
    private readonly FakeToastNotificationService _toast = new();
    private readonly Category _incomeCategory;
    private readonly Counterparty _counterparty;

    public DebtEditViewModelTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
        var cache = new ReferenceDataCache(_factory, new DataChangeService());
        _transactionService = new TransactionService(_factory);
        _categoryService = new CategoryService(_factory, cache);
        _counterpartyService = new CounterpartyService(_factory, cache, new FakeDebtReceiptService());
        _incomeCategory = TestDatabase.SeedIncomeCategory(_context, "Долги");
        _counterparty = TestDatabase.SeedCounterparty(_context, "Исходный");
    }

    [Fact]
    public async Task Initialization_BlocksCommandsAndDoesNotOverwriteEarlyInput()
    {
        var categoriesGate = new TaskCompletionSource<List<Category>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var counterpartiesGate = new TaskCompletionSource<IReadOnlyList<Counterparty>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var earlyCounterparty = new Counterparty { Id = 44, Name = "Ранний выбор", IsActive = true };
        using var vm = new DebtEditViewModel(_transactionService,
            new ControlledCategoryService(categoriesGate.Task), new ControlledCounterpartyService(counterpartiesGate.Task),
            _dialog, _toast, null, null);

        vm.IsLoading.Should().BeTrue();
        vm.IsContentEnabled.Should().BeFalse();
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
        vm.AmountText = "123";
        vm.Description = "Введено до загрузки";
        vm.Date = DateTime.Today.AddDays(2);
        vm.SelectedCategory = _incomeCategory;
        vm.SelectedCounterparty = earlyCounterparty;

        categoriesGate.SetResult(new List<Category> { _incomeCategory });
        counterpartiesGate.SetResult(new[] { earlyCounterparty });
        await vm.Initialization;

        vm.IsInitialized.Should().BeTrue();
        vm.IsContentEnabled.Should().BeTrue();
        vm.AmountText.Should().Be("123");
        vm.Description.Should().Be("Введено до загрузки");
        vm.Date.Should().Be(DateTime.Today.AddDays(2));
        vm.SelectedCategory.Should().BeSameAs(_incomeCategory);
        vm.SelectedCounterparty.Should().BeSameAs(earlyCounterparty);
    }

    [Fact]
    public async Task DueDateBeforeDebtDate_ShowsInlineErrorAndBlocksSave()
    {
        using var vm = CreateRealViewModel();
        await vm.Initialization;

        vm.Date = DateTime.Today;
        vm.DueDate = DateTime.Today.AddDays(-1);

        vm.DueDateError.Should().Contain("не может быть раньше");
        vm.HasErrors.Should().BeTrue();
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task SaveAndAddNext_PreservesContextAndClearsOnlyAmountDueDateAndDescription()
    {
        using var vm = CreateRealViewModel(_counterparty.Id);
        await vm.Initialization;
        vm.SelectedCategory = vm.Categories.Single(item => item.Id == _incomeCategory.Id);
        vm.AmountText = "100";
        vm.Description = "Первый долг";
        vm.DueDate = DateTime.Today.AddDays(5);
        var debtDate = DateTime.Today;
        vm.Date = debtDate;
        var callbackCount = 0;
        vm.OnSavedKeepOpen = () =>
        {
            callbackCount++;
            return Task.CompletedTask;
        };

        vm.SaveAndAddNextCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => callbackCount == 1 && vm.SavedTransaction != null && vm.AmountText.Length == 0);

        vm.Type.Should().Be(OperationType.Income);
        vm.SelectedCounterparty!.Id.Should().Be(_counterparty.Id);
        vm.SelectedCategory!.Id.Should().Be(_incomeCategory.Id);
        vm.Date.Should().Be(debtDate);
        vm.DueDate.Should().BeNull();
        vm.Description.Should().BeEmpty();
        vm.AmountText.Should().BeEmpty();
        (await _context.Transactions.CountAsync()).Should().Be(1);
        (await _context.Transactions.SingleAsync()).DebtDueDate.Should().Be(debtDate.AddDays(5));
    }

    [Fact]
    public async Task QuickCreate_SelectsNewCounterpartyAndPreservesDebtFields()
    {
        using var vm = CreateRealViewModel();
        await vm.Initialization;
        vm.AmountText = "250";
        vm.Description = "Не потерять";
        var callbackCount = 0;
        vm.OnCounterpartyCreated = () =>
        {
            callbackCount++;
            return Task.CompletedTask;
        };
        vm.IsQuickCreateOpen = true;
        vm.QuickName = "Быстрый контрагент";
        vm.QuickPhone = "+7 900 000-00-00";

        vm.CreateCounterpartyCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => vm.QuickCreatedCounterparty != null && callbackCount == 1);

        vm.SelectedCounterparty!.Id.Should().Be(vm.QuickCreatedCounterparty!.Id);
        vm.SelectedCounterparty.IsActive.Should().BeTrue();
        vm.AmountText.Should().Be("250");
        vm.Description.Should().Be("Не потерять");
        vm.IsQuickCreateOpen.Should().BeFalse();
        (await _context.Counterparties.SingleAsync(item => item.Id == vm.QuickCreatedCounterparty.Id)).Name
            .Should().Be("Быстрый контрагент");
    }

    [Fact]
    public async Task QuickCreateDuplicate_ShowsInlineErrorAndKeepsDebtFields()
    {
        using var vm = CreateRealViewModel();
        await vm.Initialization;
        vm.AmountText = "250";
        vm.Description = "Не потерять";
        vm.QuickName = _counterparty.Name.ToUpperInvariant();

        vm.CreateCounterpartyCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => vm.HasQuickCreateError);

        vm.QuickCreateError.Should().Contain("уже существует");
        vm.QuickCreatedCounterparty.Should().BeNull();
        vm.AmountText.Should().Be("250");
        vm.Description.Should().Be("Не потерять");
        _toast.LastSuccess.Should().BeNull();
    }

    [Fact]
    public async Task Edit_InactiveOriginalCategory_RemainsVisibleAndQuickCreateIsUnavailable()
    {
        var debt = TestDatabase.SeedTransaction(_context, _incomeCategory.Id, 250m, OperationType.Income,
            PaymentType.Debt, counterpartyId: _counterparty.Id, debtStatus: DebtStatus.Active);
        _incomeCategory.IsActive = false;
        await _context.SaveChangesAsync();

        using var vm = CreateRealViewModel(existing: debt);
        await vm.Initialization;

        vm.Categories.Should().Contain(category => category.Id == _incomeCategory.Id);
        vm.SelectedCategory!.Id.Should().Be(_incomeCategory.Id);
        vm.IsQuickCreateAvailable.Should().BeFalse();
        vm.ShowQuickCreate.Should().BeFalse();
        vm.ToggleQuickCreateCommand.CanExecute(null).Should().BeFalse();
        vm.CreateCounterpartyCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task SaveCommand_RequiresAmountCategoryAndCounterparty()
    {
        using var vm = CreateRealViewModel(_counterparty.Id);
        await vm.Initialization;

        vm.SaveCommand.CanExecute(null).Should().BeFalse();
        vm.AmountText = "100";
        vm.SaveCommand.CanExecute(null).Should().BeTrue();
        vm.SelectedCategory = null;
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
        vm.SelectedCategory = vm.Categories.First();
        vm.SelectedCounterparty = null;
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void EditView_RendersOriginalCategoryAndUsesDisabledSaveStyle() => WpfTestRunner.Run(async () =>
    {
        var debt = TestDatabase.SeedTransaction(_context, _incomeCategory.Id, 250m, OperationType.Income,
            PaymentType.Debt, counterpartyId: _counterparty.Id, debtStatus: DebtStatus.Active);
        _incomeCategory.IsActive = false;
        await _context.SaveChangesAsync();
        using var vm = CreateRealViewModel(existing: debt);
        await vm.Initialization;
        var application = System.Windows.Application.Current;
        if (application == null)
        {
            var newApplication = new AutoKassa.App();
            newApplication.InitializeComponent();
            application = newApplication;
        }
        application.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        var view = new AutoKassa.Views.DebtEditView { DataContext = vm };
        var window = new System.Windows.Window
        {
            Width = 650,
            Height = 850,
            ShowInTaskbar = false,
            WindowStyle = System.Windows.WindowStyle.None,
            Content = view
        };
        try
        {
            window.Show();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            view.UpdateLayout();

            var categoryCombo = FindVisualChildren<System.Windows.Controls.ComboBox>(view)
                .First(combo => ReferenceEquals(combo.ItemsSource, vm.Categories));
            categoryCombo.Items.Count.Should().BeGreaterThan(0);
            categoryCombo.SelectedItem.Should().Be(vm.SelectedCategory);
            var buttons = FindVisualChildren<System.Windows.Controls.Button>(view).ToList();
            buttons.Where(button => button.Content as string == "Новый контрагент")
                .Should().OnlyContain(button => button.Visibility == System.Windows.Visibility.Collapsed);
            buttons.Should().NotContain(button => button.Content as string == "× Закрыть");

            vm.AmountText = string.Empty;
            view.UpdateLayout();
            var saveButton = buttons.Single(button => button.Content as string == vm.SaveButtonText);
            saveButton.IsEnabled.Should().BeFalse();
            ((System.Windows.Media.SolidColorBrush)saveButton.Background).Color
                .Should().Be(System.Windows.Media.Color.FromRgb(0xD1, 0xD5, 0xDB));
        }
        finally
        {
            window.Close();
        }

        static IEnumerable<T> FindVisualChildren<T>(System.Windows.DependencyObject parent) where T : System.Windows.DependencyObject
        {
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
                if (child is T match) yield return match;
                foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
            }
        }
    });

    private DebtEditViewModel CreateRealViewModel(int? counterpartyId = null, Transaction? existing = null)
        => new(_transactionService, _categoryService, _counterpartyService, _dialog, _toast, existing, counterpartyId);

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private sealed class ControlledCategoryService : ICategoryService
    {
        private readonly Task<List<Category>> _active;
        public ControlledCategoryService(Task<List<Category>> active) => _active = active;
        public Task<List<Category>> GetActiveAsync() => _active;
        public Task<List<Category>> GetAllAsync() => throw new NotSupportedException();
        public Task<int> GetCountAsync() => throw new NotSupportedException();
        public Task<List<Category>> GetByTypeAsync(OperationType type, bool activeOnly = true) => throw new NotSupportedException();
        public Task<Category> GetByIdAsync(int id) => throw new NotSupportedException();
        public Task<Category> AddAsync(Category category) => throw new NotSupportedException();
        public Task UpdateAsync(Category category) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(int id) => throw new NotSupportedException();
        public Task DeactivateAsync(int id) => throw new NotSupportedException();
        public Task<int> GetOperationCountAsync(int categoryId) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string name, OperationType type, int? excludeId = null) => throw new NotSupportedException();
        public Task ReorderAsync(List<(int Id, int SortOrder)> updates) => throw new NotSupportedException();
    }

    private sealed class ControlledCounterpartyService : ICounterpartyService
    {
        private readonly Task<IReadOnlyList<Counterparty>> _active;
        public ControlledCounterpartyService(Task<IReadOnlyList<Counterparty>> active) => _active = active;
        public Task<IReadOnlyList<Counterparty>> GetActiveAsync(CounterpartyType? type = null, CancellationToken ct = default) => _active;
        public Task<IReadOnlyList<Counterparty>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Counterparty?> GetByIdAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Counterparty> AddAsync(Counterparty counterparty, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Counterparty counterparty, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string name, int? excludeId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

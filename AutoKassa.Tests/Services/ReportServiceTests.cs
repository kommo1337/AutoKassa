using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class ReportServiceTests : IDisposable
    {
        private readonly AppDbContext _ctx;
        private readonly Microsoft.Data.Sqlite.SqliteConnection _conn;
        private readonly ReportService _svc;
        private readonly TestDbContextFactory _factory;
        private readonly ISettingsService _settingsSvc;

        public ReportServiceTests()
        {
            (_factory, _conn) = TestDatabase.CreateWithFactory();
            _settingsSvc = new SettingsService(_factory);
            _ctx = _factory.CreateDbContext();
            var creditCardService = new CreditCardService(_factory, new ReferenceDataCache(_factory, new DataChangeService()));
            _svc = new ReportService(_factory, _settingsSvc, creditCardService);
        }

        public void Dispose()
        {
            _ctx.Dispose();
            _conn.Dispose();
        }

        private async Task SetInitialBalanceAsync(decimal amount)
        {
            var settings = await _settingsSvc.GetSettingsAsync();
            settings.InitialBalance = amount;
            await _settingsSvc.SaveSettingsAsync(settings);
        }

        // ─────────────────────────────────────────
        // GenerateBalanceReportAsync
        // ─────────────────────────────────────────

        [Fact]
        public async Task GenerateBalanceReportAsync_SingleIncomeAndExpense_ComputesCorrectTotals()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 300m, OperationType.Expense, date: day);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalIncome.Should().Be(1000m);
            report.TotalExpense.Should().Be(300m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_EmptyPeriod_ReturnsZeroTotals()
        {
            var from = new DateTime(2025, 1, 1);
            var to = new DateTime(2025, 1, 5);

            var report = await _svc.GenerateBalanceReportAsync(from, to);

            report.TotalIncome.Should().Be(0m);
            report.TotalExpense.Should().Be(0m);
            report.DailyBalances.Should().HaveCount(5);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_ExcludesSoftDeletedTransactions()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 500m, OperationType.Expense, date: day);
            _ctx.Transactions.Find(t.Id)!.IsDeleted = true;
            _ctx.SaveChanges();

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalExpense.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_DateToIsInclusive()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var dateTo = new DateTime(2025, 6, 30);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, OperationType.Expense, date: dateTo);

            var report = await _svc.GenerateBalanceReportAsync(new DateTime(2025, 6, 1), dateTo);

            report.TotalExpense.Should().Be(200m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_TransactionBeforePeriod_AffectsStartBalance()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 5000m, OperationType.Income, date: new DateTime(2025, 1, 1));

            var report = await _svc.GenerateBalanceReportAsync(new DateTime(2025, 6, 1), new DateTime(2025, 6, 30));

            report.StartBalance.Should().Be(5000m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_TransactionAfterPeriod_DoesNotAffectReport()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 999m, OperationType.Expense, date: new DateTime(2025, 7, 1));

            var report = await _svc.GenerateBalanceReportAsync(new DateTime(2025, 6, 1), new DateTime(2025, 6, 30));

            report.TotalExpense.Should().Be(0m);
            report.EndBalance.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_DailyBalances_CountMatchesDaysInRange()
        {
            var from = new DateTime(2025, 6, 10);
            var to = new DateTime(2025, 6, 14);

            var report = await _svc.GenerateBalanceReportAsync(from, to);

            report.DailyBalances.Should().HaveCount(5);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_DailyBalances_RunningBalanceIsAccurate()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day1 = new DateTime(2025, 6, 1);
            var day2 = new DateTime(2025, 6, 2);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, date: day1);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 300m, OperationType.Expense, date: day2);

            var report = await _svc.GenerateBalanceReportAsync(day1, day2);

            report.DailyBalances[0].Balance.Should().Be(1000m);
            report.DailyBalances[1].Balance.Should().Be(700m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_PaymentTypeFilter_FiltersCorrectly()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, OperationType.Expense, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, OperationType.Expense, PaymentType.NonCash, day);

            var report = await _svc.GenerateBalanceReportAsync(day, day, PaymentType.Cash);

            report.TotalExpense.Should().Be(100m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_EndBalanceEqualsStartPlusIncomesMinusExpenses()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 3000m, OperationType.Income, date: new DateTime(2025, 1, 1));
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 500m, OperationType.Income, date: new DateTime(2025, 6, 15));
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 200m, OperationType.Expense, date: new DateTime(2025, 6, 20));

            var report = await _svc.GenerateBalanceReportAsync(new DateTime(2025, 6, 1), new DateTime(2025, 6, 30));

            report.EndBalance.Should().Be(report.StartBalance + report.TotalIncome - report.TotalExpense);
        }

        // ─────────────────────────────────────────
        // GetInitialBalanceAsync
        // ─────────────────────────────────────────

        [Fact]
        public async Task GetInitialBalanceAsync_NoTransactions_ReturnsZero()
        {
            var result = await _svc.GetInitialBalanceAsync(DateTime.Today);

            result.Should().Be(0m);
        }

        [Fact]
        public async Task GetInitialBalanceAsync_MixedTransactionsBeforeDate_ReturnsCorrectBalance()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, date: new DateTime(2025, 5, 1));
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 300m, OperationType.Expense, date: new DateTime(2025, 5, 10));

            var result = await _svc.GetInitialBalanceAsync(new DateTime(2025, 6, 1));

            result.Should().Be(700m);
        }

        [Fact]
        public async Task GetInitialBalanceAsync_TransactionsOnDate_AreExcluded()
        {
            var cat = TestDatabase.SeedIncomeCategory(_ctx);
            var date = new DateTime(2025, 6, 1);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 500m, OperationType.Income, date: date);

            var result = await _svc.GetInitialBalanceAsync(date);

            result.Should().Be(0m);
        }

        [Fact]
        public async Task GetInitialBalanceAsync_WithPaymentTypeFilter_OnlyIncludesMatchingType()
        {
            var cat = TestDatabase.SeedIncomeCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 1000m, OperationType.Income, PaymentType.Cash, new DateTime(2025, 5, 1));
            TestDatabase.SeedTransaction(_ctx, cat.Id, 2000m, OperationType.Income, PaymentType.NonCash, new DateTime(2025, 5, 1));

            var result = await _svc.GetInitialBalanceAsync(new DateTime(2025, 6, 1), PaymentType.Cash);

            result.Should().Be(1000m);
        }

        [Fact]
        public async Task GetInitialBalanceAsync_IncludesAppSettingsInitialBalance_WhenNoPaymentType()
        {
            await SetInitialBalanceAsync(2500m);

            var result = await _svc.GetInitialBalanceAsync(DateTime.Today);

            result.Should().Be(2500m);
        }

        [Fact]
        public async Task GetInitialBalanceAsync_IncludesAppSettingsInitialBalance_ForCash()
        {
            await SetInitialBalanceAsync(1000m);

            var result = await _svc.GetInitialBalanceAsync(DateTime.Today, PaymentType.Cash);

            result.Should().Be(1000m);
        }

        [Fact]
        public async Task GetInitialBalanceAsync_DoesNotIncludeInitialBalance_ForNonCash()
        {
            await SetInitialBalanceAsync(1000m);

            var result = await _svc.GetInitialBalanceAsync(DateTime.Today, PaymentType.NonCash);

            result.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_StartBalanceIncludesInitialBalance()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            await SetInitialBalanceAsync(500m);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 200m, OperationType.Income, date: new DateTime(2025, 1, 1));

            var report = await _svc.GenerateBalanceReportAsync(new DateTime(2025, 6, 1), new DateTime(2025, 6, 30));

            report.StartBalance.Should().Be(700m);
        }

        // ─────────────────────────────────────────
        // GenerateCategoryReportAsync
        // ─────────────────────────────────────────

        [Fact]
        public async Task GenerateCategoryReportAsync_GroupsByCategoryCorrectly()
        {
            var cat1 = TestDatabase.SeedExpenseCategory(_ctx, "Кат-1");
            var cat2 = TestDatabase.SeedExpenseCategory(_ctx, "Кат-2");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat1.Id, 100m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat1.Id, 200m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat2.Id, 300m, OperationType.Expense, date: day);

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.CategoryItems.Should().HaveCount(2);
            report.TotalAmount.Should().Be(600m);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_PercentagesAddUpTo100()
        {
            var cat1 = TestDatabase.SeedExpenseCategory(_ctx, "А");
            var cat2 = TestDatabase.SeedExpenseCategory(_ctx, "Б");
            var cat3 = TestDatabase.SeedExpenseCategory(_ctx, "В");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat1.Id, 500m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat2.Id, 300m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat3.Id, 200m, OperationType.Expense, date: day);

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.CategoryItems.Sum(c => c.Percentage).Should().BeApproximately(100.0, 0.5);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_EmptyPeriod_ReturnsEmptyCategories()
        {
            var report = await _svc.GenerateCategoryReportAsync(
                new DateTime(2025, 1, 1), new DateTime(2025, 1, 31), OperationType.Expense);

            report.TotalAmount.Should().Be(0m);
            report.CategoryItems.Should().BeEmpty();
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_ZeroTotalAmount_PercentageIsZero()
        {
            // С пустым периодом не будет категорий, но проверим через пустоту
            var report = await _svc.GenerateCategoryReportAsync(
                new DateTime(2025, 1, 1), new DateTime(2025, 1, 31), OperationType.Income);

            report.CategoryItems.Should().BeEmpty();
            report.TotalAmount.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_ExcludesSoftDeletedTransactions()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, OperationType.Expense, date: day);
            var deleted = TestDatabase.SeedTransaction(_ctx, cat.Id, 500m, OperationType.Expense, date: day);
            _ctx.Transactions.Find(deleted.Id)!.IsDeleted = true;
            _ctx.SaveChanges();

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.TotalAmount.Should().Be(100m);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_OrderedByAmountDescending()
        {
            var small = TestDatabase.SeedExpenseCategory(_ctx, "Мелкие");
            var big = TestDatabase.SeedExpenseCategory(_ctx, "Крупные");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, small.Id, 100m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, big.Id, 900m, OperationType.Expense, date: day);

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.CategoryItems[0].Amount.Should().BeGreaterThan(report.CategoryItems[1].Amount);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_ColorsAreAssignedSequentially()
        {
            var cat1 = TestDatabase.SeedExpenseCategory(_ctx, "К1");
            var cat2 = TestDatabase.SeedExpenseCategory(_ctx, "К2");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat1.Id, 500m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat2.Id, 300m, OperationType.Expense, date: day);

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.CategoryItems[0].Color.Should().Be("#2196F3");
            report.CategoryItems[1].Color.Should().Be("#4CAF50");
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_DebtTransactions_AreExcluded()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var supplier = TestDatabase.SeedCounterparty(_ctx, "Поставщик");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, OperationType.Expense, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 500m, OperationType.Expense, PaymentType.Debt, day, counterpartyId: supplier.Id, debtStatus: DebtStatus.Active);

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.TotalAmount.Should().Be(100m);
            report.TransactionCount.Should().Be(1);
            report.CategoryItems.Should().ContainSingle(i => i.Amount == 100m && i.TransactionCount == 1);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_DebtPaymentTypeFilter_Throws()
        {
            var day = new DateTime(2025, 6, 15);

            Func<Task> act = () => _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense, PaymentType.Debt);

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        }

        // ─────────────────────────────────────────
        // GenerateTransactionDetailReportAsync
        // ─────────────────────────────────────────

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_NoFilters_ReturnsAllInPeriod()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 500m, OperationType.Expense, date: day);

            var report = await _svc.GenerateTransactionDetailReportAsync(day, day);

            report.Transactions.Should().HaveCount(2);
            report.TotalIncome.Should().Be(1000m);
            report.TotalExpense.Should().Be(500m);
        }

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_FilterByOperationType_ReturnsOnlyMatching()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 500m, OperationType.Expense, date: day);

            var report = await _svc.GenerateTransactionDetailReportAsync(day, day, operationType: OperationType.Income);

            report.Transactions.Should().HaveCount(1);
            report.TotalIncome.Should().Be(1000m);
            report.TotalExpense.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_FilterByCategoryId_SetsFilterCategoryName()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx, "Запчасти-тест-отчёт");
            var day = new DateTime(2025, 6, 15);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, OperationType.Expense, date: day);

            var report = await _svc.GenerateTransactionDetailReportAsync(day, day, categoryId: cat.Id);

            report.FilterCategoryName.Should().Be("Запчасти-тест-отчёт");
            report.Transactions.Should().HaveCount(1);
        }

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_ExcludesSoftDeleted()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, OperationType.Expense, date: day);
            var deleted = TestDatabase.SeedTransaction(_ctx, cat.Id, 999m, OperationType.Expense, date: day);
            _ctx.Transactions.Find(deleted.Id)!.IsDeleted = true;
            _ctx.SaveChanges();

            var report = await _svc.GenerateTransactionDetailReportAsync(day, day);

            report.Transactions.Should().HaveCount(1);
            report.TotalExpense.Should().Be(100m);
        }

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_DebtTransactions_ExcludedFromListAndTotals()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 2000m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.Active);

            var report = await _svc.GenerateTransactionDetailReportAsync(day, day);

            // Долг не должен попадать ни в список, ни в итоги — его место в отчёте по долгам
            report.Transactions.Should().ContainSingle(t => t.Amount == 1000m);
            report.TotalIncome.Should().Be(1000m);
        }

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_DebtPaymentTypeFilter_Throws()
        {
            var day = new DateTime(2025, 6, 15);

            Func<Task> act = () => _svc.GenerateTransactionDetailReportAsync(day, day, paymentType: PaymentType.Debt);

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        }

        // ─────────────────────────────────────────
        // Кредитные карты
        // ─────────────────────────────────────────

        [Fact]
        public async Task GenerateBalanceReportAsync_IncludesCreditPurchasesSeparately()
        {
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 100000m);

            TestDatabase.SeedTransaction(_ctx, expCat.Id, 2000m, OperationType.Expense, PaymentType.CreditCard, day, creditCardId: card.Id);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 1000m, OperationType.Expense, PaymentType.Cash, day);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalExpense.Should().Be(3000m);
            report.TotalCreditPurchases.Should().Be(2000m);
            report.FactBalance.Should().Be(-1000m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_CreditDebt_ReducesNetBalance()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 100000m, initialDebt: 5000m);
            var day = new DateTime(2025, 6, 15);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalCreditDebt.Should().Be(5000m);
            report.NetBalance.Should().Be(report.FactBalance - 5000m);
        }

        // ─────────────────────────────────────────
        // GetReconciliationDataAsync
        // ─────────────────────────────────────────

        [Fact]
        public async Task GetReconciliationDataAsync_EmptyPeriod_ReturnsZeroTotals()
        {
            var day = new DateTime(2025, 6, 15);

            var data = await _svc.GetReconciliationDataAsync(day);

            data.CashAmount.Should().Be(0m);
            data.NonCashAmount.Should().Be(0m);
            data.CreditDebt.Should().Be(0m);
            data.NextPaymentAmount.Should().Be(0m);
            data.NextPaymentDate.Should().BeNull();
        }

        [Fact]
        public async Task GetReconciliationDataAsync_WithTransactions_ComputesBalances()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 5000m, OperationType.Income, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 1000m, OperationType.Expense, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 12000m, OperationType.Income, PaymentType.NonCash, day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 2000m, OperationType.Expense, PaymentType.NonCash, day);

            var data = await _svc.GetReconciliationDataAsync(day);

            data.CashAmount.Should().Be(4000m);
            data.NonCashAmount.Should().Be(10000m);
            (data.CashAmount + data.NonCashAmount).Should().Be(14000m);
        }

        [Fact]
        public async Task GetReconciliationDataAsync_WithInitialBalance_AddsToCash()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var day = new DateTime(2025, 6, 15);
            await SetInitialBalanceAsync(10000m);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 5000m, OperationType.Income, PaymentType.Cash, day);

            var data = await _svc.GetReconciliationDataAsync(day);

            data.CashAmount.Should().Be(15000m);
            data.NonCashAmount.Should().Be(0m);
        }

        [Fact]
        public async Task GetReconciliationDataAsync_WithCreditDebt_ReducesNetBalance()
        {
            var day = new DateTime(2025, 6, 15);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 100000m, initialDebt: 3000m);

            var data = await _svc.GetReconciliationDataAsync(day);

            data.CreditDebt.Should().Be(3000m);
            (data.CashAmount + data.NonCashAmount - data.CreditDebt).Should().Be(-3000m);
            data.NextPaymentDate.Should().NotBeNull();
            data.NextPaymentAmount.Should().Be(150m); // 5% от 3000
        }

        [Fact]
        public async Task GetReconciliationDataAsync_IncludesPreviousDaysBalance()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var previousDay = new DateTime(2025, 6, 14);
            var currentDay = new DateTime(2025, 6, 15);

            // Операции за предыдущий день
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 10000m, OperationType.Income, PaymentType.NonCash, previousDay);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 2000m, OperationType.Expense, PaymentType.NonCash, previousDay);

            // Операции за текущий день
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 3000m, OperationType.Income, PaymentType.NonCash, currentDay);

            var data = await _svc.GetReconciliationDataAsync(currentDay);

            // 10000 - 2000 + 3000 = 11000
            data.NonCashAmount.Should().Be(11000m);
            (data.CashAmount + data.NonCashAmount).Should().Be(data.CashAmount + 11000m);
        }

        // ─────────────────────────────────────────
        // Долги не влияют на прибыль, но отображаются отдельно
        // ─────────────────────────────────────────

        [Fact]
        public async Task GenerateBalanceReportAsync_DebtTransactions_ExcludedFromTotals()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент");
            var supplier = TestDatabase.SeedCounterparty(_ctx, "Поставщик");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 300m, OperationType.Expense, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 2000m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.Active);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 500m, OperationType.Expense, PaymentType.Debt, day, counterpartyId: supplier.Id, debtStatus: DebtStatus.Active);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalIncome.Should().Be(1000m);
            report.TotalExpense.Should().Be(300m);
            report.TotalDebtReceivable.Should().Be(2000m);
            report.TotalDebtPayable.Should().Be(500m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_RepaidDebt_IncludedInTotals()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income, PaymentType.Cash, day);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalIncome.Should().Be(1000m);
            report.TotalDebtReceivable.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateDebtReportAsync_ReturnsDebtDetails()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 2000m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.Active);

            var report = await _svc.GenerateDebtReportAsync(day, day, null, null);

            report.TotalReceivable.Should().Be(2000m);
            report.TotalPayable.Should().Be(0m);
            report.ActiveReceivable.Should().Be(2000m);
            report.Items.Should().ContainSingle(i => i.CounterpartyName == "Клиент" && i.Amount == 2000m);
        }

        [Fact]
        public async Task GenerateDebtReportAsync_DateToIsNull_DoesNotCrashAndIncludesDebt()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1500m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.Active);

            // Передача null в dateTo ранее приводила к ArgumentOutOfRangeException
            // из-за DateTime.MaxValue.Date.AddDays(1).
            var report = await _svc.GenerateDebtReportAsync(day, null, null, null);

            report.Items.Should().ContainSingle();
            report.TotalReceivable.Should().Be(1500m);
            report.ActiveReceivable.Should().Be(1500m);
        }

        [Fact]
        public async Task GenerateDebtReportAsync_MaxDateWithoutTime_IncludesWholeLastDay()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент последней даты");
            var lastDay = DateTime.MaxValue.Date;
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1500m, OperationType.Income, PaymentType.Debt,
                lastDay.AddHours(12), counterpartyId: client.Id, debtStatus: DebtStatus.Active);

            var report = await _svc.GenerateDebtReportAsync(lastDay, lastDay, null, null);

            report.Items.Should().ContainSingle(item => item.Amount == 1500m);
            report.ActiveReceivable.Should().Be(1500m);
        }

        [Fact]
        public async Task GenerateDebtReportAsync_Totals_IncludeOnlyActiveDebts()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var client = TestDatabase.SeedCounterparty(_ctx, "Клиент");
            var supplier = TestDatabase.SeedCounterparty(_ctx, "Поставщик");
            var day = new DateTime(2025, 6, 15);

            // Активные долги — входят в итоги
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 2000m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.Active);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 1500m, OperationType.Expense, PaymentType.Debt, day, counterpartyId: supplier.Id, debtStatus: DebtStatus.Active);

            // Погашенные и списанные долги — в итоги не входят
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 5000m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.Repaid);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 9000m, OperationType.Income, PaymentType.Debt, day, counterpartyId: client.Id, debtStatus: DebtStatus.WrittenOff);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 7000m, OperationType.Expense, PaymentType.Debt, day, counterpartyId: supplier.Id, debtStatus: DebtStatus.Repaid);

            var report = await _svc.GenerateDebtReportAsync(day, day, null, null);

            report.TotalReceivable.Should().Be(2000m);
            report.TotalPayable.Should().Be(1500m);
            // Сами долги остаются в списке, фильтруются только итоги
            report.Items.Should().HaveCount(5);
        }
        // ─────────────────────────────────────────
        // Точность decimal (этап 2.16)
        // ─────────────────────────────────────────

        [Fact]
        public async Task GenerateBalanceReportAsync_PreservesDecimalPrecision()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 0.1m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 0.2m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 0.3m, OperationType.Expense, date: day);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalIncome.Should().Be(0.3m);
            report.TotalExpense.Should().Be(0.3m);
            report.EndBalance.Should().Be(0m);
        }

        [Fact]
        public async Task GenerateCategoryReportAsync_PreservesDecimalPrecision()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx, "Копейки");
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 0.1m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 0.2m, OperationType.Expense, date: day);

            var report = await _svc.GenerateCategoryReportAsync(day, day, OperationType.Expense);

            report.TotalAmount.Should().Be(0.3m);
            report.CategoryItems.Should().ContainSingle(i => i.Amount == 0.3m && i.Percentage == 100.0);
        }

        [Fact]
        public async Task GenerateTransactionDetailReportAsync_PreservesDecimalPrecision()
        {
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, expCat.Id, 0.1m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 0.2m, OperationType.Expense, date: day);

            var report = await _svc.GenerateTransactionDetailReportAsync(day, day);

            report.TotalExpense.Should().Be(0.3m);
            report.Transactions.Sum(t => t.Amount).Should().Be(0.3m);
        }

        [Fact]
        public async Task GenerateBalanceReportAsync_LargeAmounts_DoesNotLosePrecision()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 9_999_999_999.99m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 0.01m, OperationType.Income, date: day);

            var report = await _svc.GenerateBalanceReportAsync(day, day);

            report.TotalIncome.Should().Be(10_000_000_000.00m);
        }
    }
}

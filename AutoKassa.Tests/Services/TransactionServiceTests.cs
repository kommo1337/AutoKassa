using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class TransactionServiceTests : IDisposable
    {
        private readonly AppDbContext _ctx;
        private readonly TestDbContextFactory _factory;
        private readonly Microsoft.Data.Sqlite.SqliteConnection _conn;
        private readonly TransactionService _svc;
        private readonly DebtService _debtService;
        private readonly CreditCardService _creditCardService;

        public TransactionServiceTests()
        {
            var (factory, conn) = TestDatabase.CreateWithFactory();
            _factory = factory;
            _conn = conn;
            _ctx = factory.CreateDbContext();
            _creditCardService = new CreditCardService(factory, new ReferenceDataCache(factory, new DataChangeService()));
            _debtService = new DebtService(factory);
            _svc = new TransactionService(factory);
        }

        public void Dispose()
        {
            _ctx.Dispose();
            _conn.Dispose();
        }

        // ─────────────────────────────────────────
        // CRUD + Soft delete
        // ─────────────────────────────────────────

        [Fact]
        public async Task AddAsync_SetsCreatedAtAndIsDeletedFalse()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = await _svc.AddAsync(new Transaction
            {
                CategoryId  = cat.Id,
                Amount      = 500m,
                Type        = OperationType.Expense,
                Date        = DateTime.Today,
                Description = string.Empty
            });

            t.CreatedAt.Should().NotBe(default);
            t.IsDeleted.Should().BeFalse();
            t.Id.Should().BeGreaterThan(0);
        }

        [Fact]
        public async Task AddAsync_LoadsCategory()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = await _svc.AddAsync(new Transaction
            {
                CategoryId  = cat.Id,
                Amount      = 100m,
                Type        = OperationType.Expense,
                Date        = DateTime.Today,
                Description = string.Empty
            });

            t.Category.Should().NotBeNull();
            t.Category!.Id.Should().Be(cat.Id);
        }

        [Fact]
        public async Task GetByIdAsync_ReturnsCorrectTransaction()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var added = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m);

            var result = await _svc.GetByIdAsync(added.Id);

            result.Should().NotBeNull();
            result!.Id.Should().Be(added.Id);
            result.Amount.Should().Be(200m);
        }

        [Fact]
        public async Task GetByIdAsync_ReturnsNull_WhenSoftDeleted()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 300m);

            await _svc.DeleteAsync(t.Id);
            var result = await _svc.GetByIdAsync(t.Id);

            result.Should().BeNull();
        }

        [Fact]
        public async Task DeleteAsync_SetsIsDeletedTrue_RecordStaysInDb()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 400m);

            await _svc.DeleteAsync(t.Id);

            var raw = await _ctx.Transactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.Id);
            raw.Should().NotBeNull();
            raw!.IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task RestoreAsync_SetsIsDeletedFalse()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 500m);
            await _svc.DeleteAsync(t.Id);

            await _svc.RestoreAsync(t.Id);

            var restored = await _svc.GetByIdAsync(t.Id);
            restored.Should().NotBeNull();
            restored!.IsDeleted.Should().BeFalse();
        }

        [Fact]
        public async Task RestoreAsync_CreditCardPurchase_RestoresPurchase()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var transaction = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            await _svc.DeleteAsync(transaction.Id);

            var purchaseAfterDelete = await _ctx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id);
            purchaseAfterDelete.Should().BeNull();

            await _svc.RestoreAsync(transaction.Id);

            var restored = await _svc.GetByIdAsync(transaction.Id);
            restored.Should().NotBeNull();
            restored!.IsDeleted.Should().BeFalse();

            var purchase = await _ctx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id);
            purchase.Should().NotBeNull();
            purchase!.Amount.Should().Be(5000m);
            purchase.RemainingDebt.Should().Be(5000m);
            purchase.CreditCardId.Should().Be(card.Id);
        }

        [Fact]
        public async Task RestoreAsync_Debt_RestoresRepaymentsAndDebtPayments()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 1000m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteAsync(debt.Id);

            var rawRepaymentAfterDelete = await _ctx.Transactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == repayment.Id);
            rawRepaymentAfterDelete.Should().NotBeNull();
            rawRepaymentAfterDelete!.IsDeleted.Should().BeTrue();

            await _svc.RestoreAsync(debt.Id);

            using var checkCtx = _factory.CreateDbContext();

            var restoredDebt = await checkCtx.Transactions.FindAsync(debt.Id);
            restoredDebt.Should().NotBeNull();
            restoredDebt!.IsDeleted.Should().BeFalse();
            restoredDebt.DebtStatus.Should().Be(DebtStatus.Repaid);

            var restoredRepayment = await checkCtx.Transactions.FindAsync(repayment.Id);
            restoredRepayment.Should().NotBeNull();
            restoredRepayment!.IsDeleted.Should().BeFalse();

            var debtPayment = await checkCtx.DebtPayments
                .FirstOrDefaultAsync(dp => dp.DebtTransactionId == debt.Id && dp.RepaymentTransactionId == repayment.Id);
            debtPayment.Should().NotBeNull();
            debtPayment!.Amount.Should().Be(1000m);
        }

        [Fact]
        public async Task RestoreAsync_DebtRepayment_RestoresDebtPaymentAndRecalculatesStatus()
        {
            var debt = CreateDebt(OperationType.Expense, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 600m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteAsync(repayment.Id);

            using var checkAfterDelete = _factory.CreateDbContext();

            // DebtPayment остаётся в БД для возможности восстановления погашения,
            // но не учитывается в расчётах, пока операция-погашение удалена.
            var debtPaymentAfterDelete = await checkAfterDelete.DebtPayments
                .Include(dp => dp.RepaymentTransaction)
                .FirstOrDefaultAsync(dp => dp.RepaymentTransactionId == repayment.Id);
            debtPaymentAfterDelete.Should().NotBeNull();
            debtPaymentAfterDelete!.RepaymentTransaction.Should().NotBeNull();
            debtPaymentAfterDelete.RepaymentTransaction.IsDeleted.Should().BeTrue();

            var debtAfterDelete = await checkAfterDelete.Transactions.FindAsync(debt.Id);
            debtAfterDelete!.DebtStatus.Should().Be(DebtStatus.Active);

            await _svc.RestoreAsync(repayment.Id);

            using var checkCtx = _factory.CreateDbContext();

            var restoredRepayment = await checkCtx.Transactions.FindAsync(repayment.Id);
            restoredRepayment.Should().NotBeNull();
            restoredRepayment!.IsDeleted.Should().BeFalse();

            var debtPayment = await checkCtx.DebtPayments
                .FirstOrDefaultAsync(dp => dp.RepaymentTransactionId == repayment.Id);
            debtPayment.Should().NotBeNull();
            debtPayment!.Amount.Should().Be(600m);

            var debtAfterRestore = await checkCtx.Transactions.FindAsync(debt.Id);
            debtAfterRestore!.DebtStatus.Should().Be(DebtStatus.Active);
        }

        [Fact]
        public async Task RestoreAsync_CreditCardRepayment_RestoresCreditCardPayments()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var repayment = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение"
            });

            await _svc.DeleteAsync(repayment.Id);

            using var checkAfterDelete = _factory.CreateDbContext();

            var creditCardPaymentsAfterDelete = await checkAfterDelete.CreditCardPayments
                .Where(ccp => ccp.RepaymentTransactionId == repayment.Id)
                .ToListAsync();
            creditCardPaymentsAfterDelete.Should().BeEmpty();

            var purchaseAfterDelete = await checkAfterDelete.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseAfterDelete.RemainingDebt.Should().Be(5000m);

            await _svc.RestoreAsync(repayment.Id);

            var restoredRepayment = await _svc.GetByIdAsync(repayment.Id);
            restoredRepayment.Should().NotBeNull();
            restoredRepayment!.IsDeleted.Should().BeFalse();

            using var checkCtx = _factory.CreateDbContext();

            var creditCardPayment = await checkCtx.CreditCardPayments
                .FirstOrDefaultAsync(ccp => ccp.RepaymentTransactionId == repayment.Id);
            creditCardPayment.Should().NotBeNull();
            creditCardPayment!.Amount.Should().Be(3000m);

            var purchaseAfterRestore = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseAfterRestore.RemainingDebt.Should().Be(2000m);
        }

        [Fact]
        public async Task UpdateAsync_PersistsChanges()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "до");

            t.Amount      = 999m;
            t.Description = "после";
            await _svc.UpdateAsync(t);

            var updated = await _svc.GetByIdAsync(t.Id);
            updated!.Amount.Should().Be(999m);
            updated.Description.Should().Be("после");
        }

        [Fact]
        public async Task UpdateAsync_DetachedEntity_DoesNotThrowTrackingConflict()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var original = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "до");

            // Симулируем detached entity из UI (как после AsNoTracking)
            var detached = new Transaction
            {
                Id = original.Id,
                Date = original.Date,
                Amount = 999m,
                Type = original.Type,
                CategoryId = original.CategoryId,
                Description = "после",
                PaymentType = original.PaymentType,
                CreatedAt = original.CreatedAt,
                IsDeleted = original.IsDeleted
            };

            await _svc.UpdateAsync(detached);

            var updated = await _svc.GetByIdAsync(original.Id);
            updated!.Amount.Should().Be(999m);
            updated.Description.Should().Be("после");
        }

        // ─────────────────────────────────────────
        // Фильтры GetTransactionsAsync
        // ─────────────────────────────────────────

        [Fact]
        public async Task Filter_ExcludesSoftDeleted()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t1 = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            var t2 = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m);
            await _svc.DeleteAsync(t2.Id);

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { Take = 100 });

            result.Should().ContainSingle(t => t.Id == t1.Id);
            result.Should().NotContain(t => t.Id == t2.Id);
        }

        [Fact]
        public async Task Filter_ByDateRange_ReturnsOnlyInRange()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var inside  = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, date: new DateTime(2025, 6, 15));
            var outside = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, date: new DateTime(2025, 7, 1));

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters
            {
                DateFrom = new DateTime(2025, 6, 1),
                DateTo   = new DateTime(2025, 6, 30),
                Take     = 100
            });

            result.Should().ContainSingle(t => t.Id == inside.Id);
            result.Should().NotContain(t => t.Id == outside.Id);
        }

        [Fact]
        public async Task Filter_ByType_ReturnsOnlyMatchingType()
        {
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expense = TestDatabase.SeedTransaction(_ctx, expCat.Id, 100m, OperationType.Expense);
            var income  = TestDatabase.SeedTransaction(_ctx, incCat.Id, 200m, OperationType.Income);

            var expenses = await _svc.GetTransactionsAsync(new TransactionFilterParameters { Type = OperationType.Expense, Take = 100 });
            var incomes  = await _svc.GetTransactionsAsync(new TransactionFilterParameters { Type = OperationType.Income,  Take = 100 });

            expenses.Should().Contain(t => t.Id == expense.Id);
            expenses.Should().NotContain(t => t.Id == income.Id);
            incomes.Should().Contain(t => t.Id == income.Id);
            incomes.Should().NotContain(t => t.Id == expense.Id);
        }

        [Fact]
        public async Task Filter_ByPaymentType_Cash()
        {
            var cat  = TestDatabase.SeedExpenseCategory(_ctx);
            var cash = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, paymentType: PaymentType.Cash);
            var card = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, paymentType: PaymentType.NonCash);

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { PaymentType = PaymentType.Cash, Take = 100 });

            result.Should().Contain(t => t.Id == cash.Id);
            result.Should().NotContain(t => t.Id == card.Id);
        }

        [Fact]
        public async Task Filter_ByCategory()
        {
            var cat1 = TestDatabase.SeedExpenseCategory(_ctx, "Кат-А");
            var cat2 = TestDatabase.SeedExpenseCategory(_ctx, "Кат-Б");
            var t1 = TestDatabase.SeedTransaction(_ctx, cat1.Id, 100m);
            var t2 = TestDatabase.SeedTransaction(_ctx, cat2.Id, 200m);

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { CategoryId = cat1.Id, Take = 100 });

            result.Should().ContainSingle(t => t.Id == t1.Id);
            result.Should().NotContain(t => t.Id == t2.Id);
        }

        [Fact]
        public async Task Filter_BySearchText_CaseInsensitive()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var match    = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "Замена масла");
            var noMatch  = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, description: "Диагностика");

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "МАСЛА", Take = 100 });

            result.Should().Contain(t => t.Id == match.Id);
            result.Should().NotContain(t => t.Id == noMatch.Id);
        }

        // ─────────────────────────────────────────
        // Полнотекстовый поиск FTS5
        // ─────────────────────────────────────────

        [Fact]
        public async Task Filter_BySearchText_LowercaseFindsUppercase_Cyrillic()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var match   = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "Замена масла");
            var noMatch = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, description: "Диагностика");

            // unicode61 выполняет Unicode case folding: строчный запрос находит заглавное слово
            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "замена", Take = 100 });

            result.Should().Contain(t => t.Id == match.Id);
            result.Should().NotContain(t => t.Id == noMatch.Id);
        }

        [Fact]
        public async Task Filter_BySearchText_FindsByWordPrefix()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var match   = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "ремонт двигателя");
            var noMatch = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, description: "диагностика ходовой");

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "рем", Take = 100 });

            result.Should().Contain(t => t.Id == match.Id);
            result.Should().NotContain(t => t.Id == noMatch.Id);
        }

        [Fact]
        public async Task Filter_BySearchText_MultipleWords_AndSemantics()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var match = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "Замена масла в двигателе");

            var bothWords = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "замена масл", Take = 100 });
            var missingWord = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "замена тормоз", Take = 100 });

            bothWords.Should().Contain(t => t.Id == match.Id);
            missingWord.Should().NotContain(t => t.Id == match.Id);
        }

        [Fact]
        public async Task SearchText_TotalCountIsExact_AndPaginationWorksInSql()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var matchedIds = new List<int>();
            for (int i = 0; i < 7; i++)
                matchedIds.Add(TestDatabase.SeedTransaction(_ctx, cat.Id, 100m + i,
                    date: new DateTime(2025, 1, i + 1), description: $"Замена масла {i}").Id);
            for (int i = 0; i < 3; i++)
                TestDatabase.SeedTransaction(_ctx, cat.Id, 500m + i, description: $"Диагностика {i}");

            var filters = new TransactionFilterParameters { SearchText = "масла", Take = 100 };
            var count = await _svc.GetTotalCountAsync(filters);

            // Точный count без приближения лимитом — пагинация строится на нём
            count.Should().Be(7);

            // Skip/Take выполняются в SQL: страницы не пересекаются и в сумме дают все совпадения
            var page1 = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "масла", Skip = 0, Take = 3 });
            var page2 = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "масла", Skip = 3, Take = 3 });
            var page3 = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "масла", Skip = 6, Take = 3 });

            page1.Should().HaveCount(3);
            page2.Should().HaveCount(3);
            page3.Should().HaveCount(1);
            page1.Select(t => t.Id).Should().NotIntersectWith(page2.Select(t => t.Id));
            page1.Concat(page2).Concat(page3).Select(t => t.Id)
                .Should().BeEquivalentTo(matchedIds);
        }

        [Fact]
        public async Task Filter_BySearchText_SpecialCharacters_DoesNotThrow()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "Замена масла");

            // Спецсимволы MATCH-синтаксиса и SQL не должны приводить к ошибке
            var queries = new[] { "\"масла", "(масла)", "масла* OR 1=1", "'масла'--", "масла NEAR/0 замена" };
            foreach (var q in queries)
            {
                Func<Task> act = () => _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = q, Take = 100 });
                await act.Should().NotThrowAsync();
            }
        }

        [Fact]
        public async Task Filter_BySearchText_OnlyPunctuation_ReturnsEmpty()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "Замена масла");

            // Текст без слов (только знаки препинания) не даёт токенов — совпадений нет
            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "! () \"", Take = 100 });
            var count = await _svc.GetTotalCountAsync(new TransactionFilterParameters { SearchText = "! () \"", Take = 100 });

            result.Should().BeEmpty();
            count.Should().Be(0);
        }

        [Fact]
        public async Task UpdateAsync_DescriptionChange_ReflectedInSearch()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "старое описание");

            var before = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "новое", Take = 100 });
            before.Should().NotContain(x => x.Id == t.Id);

            // Триггер TransactionsFts_Update синхронизирует индекс при смене описания
            t.Description = "новое описание";
            await _svc.UpdateAsync(t);

            var foundNew = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "новое", Take = 100 });
            var foundOld = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "старое", Take = 100 });

            foundNew.Should().Contain(x => x.Id == t.Id);
            foundOld.Should().NotContain(x => x.Id == t.Id);
        }

        [Fact]
        public async Task Filter_BySearchText_NullDescription_DoesNotBreakSearch()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var withNull = new Transaction
            {
                CategoryId = cat.Id,
                Amount = 100m,
                Type = OperationType.Expense,
                Date = DateTime.Today,
                Description = null,
                CreatedAt = DateTime.Now,
                IsDeleted = false
            };
            _ctx.Transactions.Add(withNull);
            _ctx.SaveChanges();
            var match = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, description: "Замена масла");

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "масла", Take = 100 });

            result.Should().Contain(t => t.Id == match.Id);
            result.Should().NotContain(t => t.Id == withNull.Id);
        }

        [Fact]
        public async Task DeleteAsync_SoftDeleted_ExcludedFromSearch()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, description: "Замена масла");

            await _svc.DeleteAsync(t.Id);

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { SearchText = "масла", Take = 100 });
            var count = await _svc.GetTotalCountAsync(new TransactionFilterParameters { SearchText = "масла", Take = 100 });

            // FTS-запись остаётся (soft delete), но фильтр IsDeleted исключает её из выдачи
            result.Should().NotContain(x => x.Id == t.Id);
            count.Should().Be(0);
        }


        [Fact]
        public async Task Filter_ByAmountRange()
        {
            var cat  = TestDatabase.SeedExpenseCategory(_ctx);
            var low  = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            var mid  = TestDatabase.SeedTransaction(_ctx, cat.Id, 500m);
            var high = TestDatabase.SeedTransaction(_ctx, cat.Id, 1000m);

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters
            {
                AmountFrom = 200m,
                AmountTo   = 700m,
                Take       = 100
            });

            result.Should().Contain(t => t.Id == mid.Id);
            result.Should().NotContain(t => t.Id == low.Id);
            result.Should().NotContain(t => t.Id == high.Id);
        }

        [Fact]
        public async Task Filter_Pagination_SkipTake()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            for (int i = 0; i < 5; i++)
                TestDatabase.SeedTransaction(_ctx, cat.Id, (i + 1) * 100m,
                    date: new DateTime(2025, 1, i + 1));

            var page1 = await _svc.GetTransactionsAsync(new TransactionFilterParameters { Skip = 0, Take = 2 });
            var page2 = await _svc.GetTransactionsAsync(new TransactionFilterParameters { Skip = 2, Take = 2 });

            page1.Should().HaveCount(2);
            page2.Should().HaveCount(2);
            page1.Select(t => t.Id).Should().NotIntersectWith(page2.Select(t => t.Id));
        }

        [Fact]
        public async Task GetTotalCountAsync_MatchesFilteredCount()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, date: new DateTime(2025, 3, 1));
            TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, date: new DateTime(2025, 3, 15));
            TestDatabase.SeedTransaction(_ctx, cat.Id, 300m, date: new DateTime(2025, 4, 1));

            var filters = new TransactionFilterParameters
            {
                DateFrom = new DateTime(2025, 3, 1),
                DateTo   = new DateTime(2025, 3, 31),
                Take     = 100
            };

            var list  = await _svc.GetTransactionsAsync(filters);
            var count = await _svc.GetTotalCountAsync(filters);

            count.Should().Be(list.Count);
            count.Should().Be(2);
        }

        // ─────────────────────────────────────────
        // Агрегации
        // ─────────────────────────────────────────

        [Fact]
        public async Task GetPeriodTotalsAsync_CorrectSums()
        {
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var day = new DateTime(2025, 5, 10);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 1000m, OperationType.Income,  date: day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 500m,  OperationType.Income,  date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 300m,  OperationType.Expense, date: day);

            var (income, expense, incCount, expCount) =
                await _svc.GetPeriodTotalsAsync(day, day);

            income.Should().Be(1500m);
            expense.Should().Be(300m);
            incCount.Should().Be(2);
            expCount.Should().Be(1);
        }

        [Fact]
        public async Task GetPeriodTotalsAsync_ExcludesSoftDeleted()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 5, 20);

            var kept    = TestDatabase.SeedTransaction(_ctx, cat.Id, 400m, date: day);
            var deleted = TestDatabase.SeedTransaction(_ctx, cat.Id, 600m, date: day);
            await _svc.DeleteAsync(deleted.Id);

            var (_, expense, _, expCount) = await _svc.GetPeriodTotalsAsync(day, day);

            expense.Should().Be(400m);
            expCount.Should().Be(1);
        }

        [Fact]
        public async Task GetPeriodTotalsAsync_EmptyPeriod_ReturnsZeros()
        {
            var (income, expense, incCount, expCount) =
                await _svc.GetPeriodTotalsAsync(new DateTime(2000, 1, 1), new DateTime(2000, 1, 31));

            income.Should().Be(0m);
            expense.Should().Be(0m);
            incCount.Should().Be(0);
            expCount.Should().Be(0);
        }

        [Fact]
        public async Task GetDailyTotalsAsync_GroupsByDate()
        {
            var cat  = TestDatabase.SeedExpenseCategory(_ctx);
            var day1 = new DateTime(2025, 6, 1);
            var day2 = new DateTime(2025, 6, 2);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, date: day1);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, date: day1);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 300m, date: day2);

            var result = await _svc.GetDailyTotalsAsync(day1, day2);

            result.Should().HaveCount(2);
            result.First(d => d.Date == day1).Expense.Should().Be(300m);
            result.First(d => d.Date == day2).Expense.Should().Be(300m);
        }

        [Fact]
        public async Task GetTopCategoriesAsync_ReturnsSortedByTotalDescending()
        {
            var cat1 = TestDatabase.SeedExpenseCategory(_ctx, "Большой");
            var cat2 = TestDatabase.SeedExpenseCategory(_ctx, "Маленький");
            var day = new DateTime(2025, 7, 1);

            TestDatabase.SeedTransaction(_ctx, cat1.Id, 1000m, date: day);
            TestDatabase.SeedTransaction(_ctx, cat2.Id, 100m,  date: day);

            var top = await _svc.GetTopCategoriesAsync(day, day, OperationType.Expense, 5);

            top.Should().HaveCount(2);
            top[0].Name.Should().Be("Большой");
            top[1].Name.Should().Be("Маленький");
        }

        [Fact]
        public async Task GetTopCategoriesAsync_RespectsCountLimit()
        {
            var day = new DateTime(2025, 8, 1);
            for (int i = 0; i < 5; i++)
            {
                var cat = TestDatabase.SeedExpenseCategory(_ctx, $"Кат-{i}");
                TestDatabase.SeedTransaction(_ctx, cat.Id, (i + 1) * 100m, date: day);
            }

            var top3 = await _svc.GetTopCategoriesAsync(day, day, OperationType.Expense, 3);

            top3.Should().HaveCount(3);
        }

        // ─────────────────────────────────────────
        // CancellationToken
        // ─────────────────────────────────────────

        [Fact]
        public async Task GetTransactionsAsync_AlreadyCancelled_ThrowsOperationCanceledException()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Func<Task> act = () => _svc.GetTransactionsAsync(
                new TransactionFilterParameters { Take = 100 }, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task GetPeriodTotalsAsync_AlreadyCancelled_ThrowsOperationCanceledException()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Func<Task> act = () => _svc.GetPeriodTotalsAsync(
                DateTime.Today, DateTime.Today, null, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        // ─────────────────────────────────────────
        // Дополнительные тесты
        // ─────────────────────────────────────────

        [Fact]
        public async Task GetRecentAsync_ReturnsRequestedCount_OrderedByDateDesc()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            for (int i = 0; i < 5; i++)
                TestDatabase.SeedTransaction(_ctx, cat.Id, (i + 1) * 100m,
                    date: new DateTime(2025, 1, i + 1));

            var result = await _svc.GetRecentAsync(3);

            result.Should().HaveCount(3);
            result[0].Date.Should().BeOnOrAfter(result[1].Date);
            result[1].Date.Should().BeOnOrAfter(result[2].Date);
        }

        [Fact]
        public async Task GetRecentAsync_ExcludesSoftDeleted()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var kept = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            var deleted = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m);
            await _svc.DeleteAsync(deleted.Id);

            var result = await _svc.GetRecentAsync(10);

            result.Should().ContainSingle(t => t.Id == kept.Id);
            result.Should().NotContain(t => t.Id == deleted.Id);
        }

        [Fact]
        public async Task GetRecentAsync_LoadsCategory()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx, "Загружаемая");
            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);

            var result = await _svc.GetRecentAsync(1);

            result[0].Category.Should().NotBeNull();
            result[0].Category!.Name.Should().Be("Загружаемая");
        }

        [Fact]
        public async Task Filter_CombinedFilters_TypeAndDateAndPayment()
        {
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var day = new DateTime(2025, 6, 15);

            var match = TestDatabase.SeedTransaction(_ctx, expCat.Id, 100m, OperationType.Expense, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 200m, OperationType.Expense, PaymentType.NonCash, day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 300m, OperationType.Income, PaymentType.Cash, day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 400m, OperationType.Expense, PaymentType.Cash, new DateTime(2025, 7, 1));

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters
            {
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                DateFrom = new DateTime(2025, 6, 1),
                DateTo = new DateTime(2025, 6, 30),
                Take = 100
            });

            result.Should().ContainSingle(t => t.Id == match.Id);
        }

        [Fact]
        public async Task Filter_CombinedFilters_CategoryAndSearchText()
        {
            var cat1 = TestDatabase.SeedExpenseCategory(_ctx, "Фильтр-Кат1");
            var cat2 = TestDatabase.SeedExpenseCategory(_ctx, "Фильтр-Кат2");

            var match = TestDatabase.SeedTransaction(_ctx, cat1.Id, 100m, description: "замена масла");
            TestDatabase.SeedTransaction(_ctx, cat1.Id, 200m, description: "диагностика");
            TestDatabase.SeedTransaction(_ctx, cat2.Id, 300m, description: "замена масла");

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters
            {
                CategoryId = cat1.Id,
                SearchText = "масла",
                Take = 100
            });

            result.Should().ContainSingle(t => t.Id == match.Id);
        }

        [Fact]
        public async Task GetTransactionsAsync_DefaultSorting_ByDateDescending()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 100m, date: new DateTime(2025, 1, 1));
            TestDatabase.SeedTransaction(_ctx, cat.Id, 200m, date: new DateTime(2025, 3, 1));
            TestDatabase.SeedTransaction(_ctx, cat.Id, 300m, date: new DateTime(2025, 2, 1));

            var result = await _svc.GetTransactionsAsync(new TransactionFilterParameters { Take = 100 });

            result[0].Date.Should().BeOnOrAfter(result[1].Date);
            result[1].Date.Should().BeOnOrAfter(result[2].Date);
        }

        // ─────────────────────────────────────────
        // Кредитные карты
        // ─────────────────────────────────────────

        [Fact]
        public async Task AddAsync_WithCreditCardPayment_CreatesPurchase()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var transaction = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var purchase = await _ctx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id);
            purchase.Should().NotBeNull();
            purchase!.Amount.Should().Be(5000m);
            purchase.CreditCardId.Should().Be(card.Id);
        }

        [Fact]
        public async Task AddAsync_WithRepaymentCategory_RepaysDebt()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            repaymentCategory.Should().NotBeNull();
            repaymentCategory.Name.Should().Be(CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var repayment = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение"
            });

            using var checkCtx = _factory.CreateDbContext();
            var updatedCard = await checkCtx.CreditCards.FindAsync(card.Id);
            updatedCard!.LastPaymentDate.Should().NotBeNull();

            var debt = await _creditCardService.GetCurrentDebtAsync(card.Id);
            debt.Should().Be(2000m);

            var creditCardPayment = await checkCtx.CreditCardPayments
                .FirstOrDefaultAsync(ccp => ccp.RepaymentTransactionId == repayment.Id);
            creditCardPayment.Should().NotBeNull();
            creditCardPayment!.Amount.Should().Be(3000m);

            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(2000m);
        }

        [Fact]
        public async Task DeleteAsync_WithCreditCardRepayment_RestoresRemainingDebt()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);

            var transaction = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);
            var repayment = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение"
            });

            await _svc.DeleteAsync(repayment.Id);

            using var checkCtx = _factory.CreateDbContext();
            var purchase = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == transaction.Id);
            purchase.RemainingDebt.Should().Be(5000m);

            var creditCardPayments = await checkCtx.CreditCardPayments
                .Where(ccp => ccp.RepaymentTransactionId == repayment.Id)
                .ToListAsync();
            creditCardPayments.Should().BeEmpty();
        }

        [Fact]
        public async Task UpdateAsync_FromCreditCardToCash_RemovesPurchase()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var transaction = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            transaction.PaymentType = PaymentType.Cash;
            transaction.CreditCardId = null;
            await _svc.UpdateAsync(transaction);

            var purchase = await _ctx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id);
            purchase.Should().BeNull();
        }

        [Fact]
        public async Task DeleteAsync_WithCreditCardPayment_RemovesPurchase()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var transaction = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            await _svc.DeleteAsync(transaction.Id);

            var purchase = await _ctx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id);
            purchase.Should().BeNull();
        }

        // ─────────────────────────────────────────
        // Целостность данных по долгам (этап 4)
        // ─────────────────────────────────────────

        private Transaction CreateDebt(OperationType type, decimal amount, string nameSuffix = "")
        {
            var counterparty = TestDatabase.SeedCounterparty(_ctx, $"Тест-контрагент{nameSuffix}");
            var category = type == OperationType.Income
                ? TestDatabase.SeedIncomeCategory(_ctx, $"Тест-доход{nameSuffix}")
                : TestDatabase.SeedExpenseCategory(_ctx, $"Тест-расход{nameSuffix}");

            return TestDatabase.SeedTransaction(
                _ctx, category.Id, amount, type, PaymentType.Debt,
                counterpartyId: counterparty.Id, debtStatus: DebtStatus.Active);
        }

        [Fact]
        public async Task UpdateAsync_DebtBelowRepaidAmount_ThrowsAndPreservesStoredValues()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            await _debtService.RepayAsync(debt.Id, 400m, PaymentType.Cash, DateTime.Today);
            debt.Amount = 300m;

            Func<Task> act = () => _svc.UpdateAsync(debt);

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*меньше уже погашенной*");
            await using var check = _factory.CreateDbContext();
            var stored = await check.Transactions.AsNoTracking().SingleAsync(t => t.Id == debt.Id);
            stored.Amount.Should().Be(1000m);
            stored.DebtStatus.Should().Be(DebtStatus.Active);
        }

        [Fact]
        public async Task UpdateAsync_DebtAmount_RecalculatesRepaidAndActiveStatuses()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            await _debtService.RepayAsync(debt.Id, 1000m, PaymentType.Cash, DateTime.Today);

            debt.Amount = 1200m;
            await _svc.UpdateAsync(debt);
            (await _debtService.GetRemainingAmountAsync(debt.Id)).Should().Be(200m);
            (await _debtService.GetDebtsAsync(status: DebtStatus.Active)).Should().ContainSingle(item => item.TransactionId == debt.Id);

            debt.Amount = 1000m;
            await _svc.UpdateAsync(debt);
            (await _debtService.GetRemainingAmountAsync(debt.Id)).Should().Be(0m);
            (await _debtService.GetDebtsAsync(status: DebtStatus.Repaid)).Should().ContainSingle(item => item.TransactionId == debt.Id);
        }

        [Fact]
        public async Task AddAsync_IncomeDebtWithCreditCardId_DoesNotChangeCardDebt()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, initialDebt: 1000m);
            var category = TestDatabase.SeedIncomeCategory(_ctx, "Долг без движения по карте");
            var counterparty = TestDatabase.SeedCounterparty(_ctx, "Должник с картой");
            var transaction = new Transaction
            {
                CategoryId = category.Id,
                CounterpartyId = counterparty.Id,
                CreditCardId = card.Id,
                Amount = 300m,
                Type = OperationType.Income,
                PaymentType = PaymentType.Debt,
                Date = DateTime.Today
            };

            var debt = await _svc.AddAsync(transaction);

            debt.CreditCardId.Should().BeNull();
            (await _creditCardService.GetCurrentDebtAsync(card.Id)).Should().Be(1000m);
            (await _ctx.CreditCardPayments.AsNoTracking().CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task AddAsync_DebtWithMismatchedCategoryType_ThrowsInvalidOperationException()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx, "Категория другого типа");
            var counterparty = TestDatabase.SeedCounterparty(_ctx, "Клиент с неверной категорией");
            var transaction = new Transaction
            {
                CategoryId = category.Id,
                CounterpartyId = counterparty.Id,
                Amount = 100m,
                Type = OperationType.Income,
                PaymentType = PaymentType.Debt,
                Date = DateTime.Today
            };

            Func<Task> act = () => _svc.AddAsync(transaction);

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Категория не соответствует*");
        }

        [Fact]
        public async Task RestoreAsync_DebtRepaymentAfterDebtWasRepaid_ThrowsAndKeepsPaymentDeleted()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var oldPayment = await _debtService.RepayAsync(debt.Id, 600m, PaymentType.Cash, DateTime.Today);
            await _svc.DeleteAsync(oldPayment.Id);
            await _debtService.RepayAsync(debt.Id, 1000m, PaymentType.NonCash, DateTime.Today);

            Func<Task> act = () => _svc.RestoreAsync(oldPayment.Id);

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*превышению суммы долга*");
            await using var check = _factory.CreateDbContext();
            (await check.Transactions.AsNoTracking().SingleAsync(t => t.Id == oldPayment.Id)).IsDeleted.Should().BeTrue();
            (await check.DebtPayments.AsNoTracking().SingleAsync(p => p.RepaymentTransactionId == oldPayment.Id)).IsDeletedWithDebt.Should().BeFalse();
        }

        [Fact]
        public async Task RestoreRangeAsync_ConflictingDebtRepayment_ThrowsAndKeepsPaymentDeleted()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var oldPayment = await _debtService.RepayAsync(debt.Id, 600m, PaymentType.Cash, DateTime.Today);
            await _svc.DeleteAsync(oldPayment.Id);
            await _debtService.RepayAsync(debt.Id, 1000m, PaymentType.NonCash, DateTime.Today);

            Func<Task> act = () => _svc.RestoreRangeAsync(new[] { oldPayment.Id });

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*превышению суммы долга*");
            await using var check = _factory.CreateDbContext();
            (await check.Transactions.AsNoTracking().SingleAsync(t => t.Id == oldPayment.Id)).IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task RestoreAsync_DebtRepaymentWithDeletedParent_ThrowsAndKeepsPaymentDeleted()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var payment = await _debtService.RepayAsync(debt.Id, 400m, PaymentType.Cash, DateTime.Today);
            await _svc.DeleteAsync(payment.Id);
            await _svc.DeleteAsync(debt.Id);

            Func<Task> act = () => _svc.RestoreAsync(payment.Id);

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*связанный долг удалён*");
            await using var check = _factory.CreateDbContext();
            (await check.Transactions.AsNoTracking().SingleAsync(t => t.Id == payment.Id)).IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task RestoreAsync_Debt_DoesNotRestoreIndependentlyDeletedPayment()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var payment = await _debtService.RepayAsync(debt.Id, 400m, PaymentType.Cash, DateTime.Today);
            await _svc.DeleteAsync(payment.Id);
            await _svc.DeleteAsync(debt.Id);

            await _svc.RestoreAsync(debt.Id);

            await using var check = _factory.CreateDbContext();
            (await check.Transactions.AsNoTracking().SingleAsync(t => t.Id == debt.Id)).IsDeleted.Should().BeFalse();
            (await check.Transactions.AsNoTracking().SingleAsync(t => t.Id == payment.Id)).IsDeleted.Should().BeTrue();
            (await check.DebtPayments.AsNoTracking().SingleAsync(p => p.RepaymentTransactionId == payment.Id)).IsDeletedWithDebt.Should().BeFalse();
        }

        [Fact]
        public async Task DeleteAsync_Debt_SoftDeletesRelatedRepayments()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 400m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteAsync(debt.Id);

            var rawDebt = await _ctx.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == debt.Id);
            rawDebt.Should().NotBeNull();
            rawDebt!.IsDeleted.Should().BeTrue();

            var rawRepayment = await _ctx.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == repayment.Id);
            rawRepayment.Should().NotBeNull();
            rawRepayment!.IsDeleted.Should().BeTrue();

            // DebtPayment остаётся в БД для корректного восстановления долга через RestoreAsync,
            // но не учитывается в расчётах, пока операция-погашение удалена.
            var debtPayment = await _ctx.DebtPayments
                .Include(dp => dp.RepaymentTransaction)
                .FirstOrDefaultAsync(dp => dp.DebtTransactionId == debt.Id);
            debtPayment.Should().NotBeNull();
            debtPayment!.RepaymentTransaction.Should().NotBeNull();
            debtPayment.RepaymentTransaction.IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task DeleteAsync_Repayment_KeepsDebtPaymentAndRecalculatesDebt()
        {
            var debt = CreateDebt(OperationType.Expense, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 1000m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteAsync(repayment.Id);

            // DebtPayment остаётся в БД для возможности восстановления погашения,
            // но не учитывается в расчётах, пока операция-погашение удалена.
            var debtPayment = await _ctx.DebtPayments
                .Include(dp => dp.RepaymentTransaction)
                .FirstOrDefaultAsync(dp => dp.RepaymentTransactionId == repayment.Id);
            debtPayment.Should().NotBeNull();
            debtPayment!.RepaymentTransaction.Should().NotBeNull();
            debtPayment.RepaymentTransaction.IsDeleted.Should().BeTrue();

            var rawDebt = await _ctx.Transactions.FindAsync(debt.Id);
            rawDebt.Should().NotBeNull();
            rawDebt!.DebtStatus.Should().Be(DebtStatus.Active);
        }

        [Fact]
        public async Task UpdateAsync_FromDebtToCash_RemovesDebtPayments()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            await _debtService.RepayAsync(debt.Id, 300m, PaymentType.Cash, DateTime.Today);

            debt.PaymentType = PaymentType.Cash;
            debt.DebtStatus = DebtStatus.NotDebt;
            debt.CounterpartyId = null;

            await _svc.UpdateAsync(debt);

            var debtPayments = await _ctx.DebtPayments
                .Where(dp => dp.DebtTransactionId == debt.Id)
                .ToListAsync();
            debtPayments.Should().BeEmpty();
        }

        [Fact]
        public async Task UpdateAsync_Repayment_ThrowsInvalidOperationException()
        {
            var debt = CreateDebt(OperationType.Expense, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 500m, PaymentType.Cash, DateTime.Today);

            repayment.Amount = 999m;

            Func<Task> act = async () => await _svc.UpdateAsync(repayment);

            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        [Fact]
        public async Task IsRepaymentTransactionAsync_ReturnsTrueForRepayment()
        {
            var debt = CreateDebt(OperationType.Income, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 500m, PaymentType.Cash, DateTime.Today);

            var isRepayment = await _svc.IsRepaymentTransactionAsync(repayment.Id);
            isRepayment.Should().BeTrue();

            var isDebt = await _svc.IsRepaymentTransactionAsync(debt.Id);
            isDebt.Should().BeFalse();
        }

        [Fact]
        public async Task AddAsync_CreditCardPurchase_ExceedsLimit_ThrowsInvalidOperationException()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 1000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);

            Func<Task> act = async () => await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 1500m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Превышающая лимит покупка"
            });

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*превышает кредитный лимит*");
        }

        [Fact]
        public async Task UpdateAsync_CreditCardPurchase_ReducesAmount_KeepsPaidDebt()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение"
            });

            purchase.Amount = 2500m;
            await _svc.UpdateAsync(purchase);

            using var checkCtx = _factory.CreateDbContext();
            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(0m);
            purchaseFromDb.Amount.Should().Be(2500m);

            var payments = await checkCtx.CreditCardPayments
                .Where(p => p.CreditCardPurchaseId == purchaseFromDb.Id)
                .ToListAsync();
            payments.Sum(p => p.Amount).Should().Be(3000m);
        }

        [Fact]
        public async Task UpdateAsync_SwitchesCategoryToRepayment_RepaysDebt()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            purchase.CategoryId = repaymentCategory.Id;
            purchase.PaymentType = PaymentType.Cash;
            purchase.Amount = 3000m;
            await _svc.UpdateAsync(purchase);

            using var checkCtx = _factory.CreateDbContext();
            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(2000m);

            var creditCardPayment = await checkCtx.CreditCardPayments
                .FirstOrDefaultAsync(p => p.RepaymentTransactionId == purchase.Id);
            creditCardPayment.Should().NotBeNull();
            creditCardPayment!.Amount.Should().Be(3000m);
        }

        [Fact]
        public async Task UpdateAsync_SwitchesCategoryToRepayment_ExceedsDebt_ThrowsInvalidOperationException()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            purchase.CategoryId = repaymentCategory.Id;
            purchase.PaymentType = PaymentType.Cash;
            purchase.Amount = 6000m;

            Func<Task> act = async () => await _svc.UpdateAsync(purchase);

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*превышает текущий долг*");
        }

        // ─────────────────────────────────────────
        // DeleteRangeAsync (массовое soft delete одним контекстом)
        // ─────────────────────────────────────────

        [Fact]
        public async Task DeleteRangeAsync_SetsIsDeletedTrue_RecordsStayInDb()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t1 = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            var t2 = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m);
            var t3 = TestDatabase.SeedTransaction(_ctx, cat.Id, 300m);

            await _svc.DeleteRangeAsync(new[] { t1.Id, t2.Id, t3.Id });

            using var checkCtx = _factory.CreateDbContext();
            var raws = await checkCtx.Transactions
                .Where(t => new[] { t1.Id, t2.Id, t3.Id }.Contains(t.Id))
                .ToListAsync();
            raws.Should().HaveCount(3);
            raws.Should().OnlyContain(t => t.IsDeleted);
        }

        [Fact]
        public async Task DeleteRangeAsync_EmptyList_DoesNothing()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);

            await _svc.DeleteRangeAsync(Array.Empty<int>());

            using var checkCtx = _factory.CreateDbContext();
            var raw = await checkCtx.Transactions.FindAsync(t.Id);
            raw.Should().NotBeNull();
            raw!.IsDeleted.Should().BeFalse();
        }

        [Fact]
        public async Task DeleteRangeAsync_SkipsUnknownIds()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);

            await _svc.DeleteRangeAsync(new[] { t.Id, 999999 });

            using var checkCtx = _factory.CreateDbContext();
            var raw = await checkCtx.Transactions.FindAsync(t.Id);
            raw.Should().NotBeNull();
            raw!.IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task DeleteRangeAsync_WithCreditCardPayments_RemovesPurchases()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var t1 = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка 1"
            });
            var t2 = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка 2"
            });

            await _svc.DeleteRangeAsync(new[] { t1.Id, t2.Id });

            using var checkCtx = _factory.CreateDbContext();
            var purchases = await checkCtx.CreditCardPurchases
                .Where(p => p.TransactionId == t1.Id || p.TransactionId == t2.Id)
                .ToListAsync();
            purchases.Should().BeEmpty();
        }

        [Fact]
        public async Task DeleteRangeAsync_WithCreditCardRepayments_RestoresRemainingDebt()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });
            var r1 = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение 1"
            });
            var r2 = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 1000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение 2"
            });

            await _svc.DeleteRangeAsync(new[] { r1.Id, r2.Id });

            using var checkCtx = _factory.CreateDbContext();
            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(5000m);

            var creditCardPayments = await checkCtx.CreditCardPayments
                .Where(ccp => ccp.RepaymentTransactionId == r1.Id || ccp.RepaymentTransactionId == r2.Id)
                .ToListAsync();
            creditCardPayments.Should().BeEmpty();
        }

        [Fact]
        public async Task DeleteRangeAsync_Debt_SoftDeletesRelatedRepayments()
        {
            var debt1 = CreateDebt(OperationType.Income, 1000m, "-1");
            var debt2 = CreateDebt(OperationType.Expense, 2000m, "-2");
            var repayment1 = await _debtService.RepayAsync(debt1.Id, 400m, PaymentType.Cash, DateTime.Today);
            var repayment2 = await _debtService.RepayAsync(debt2.Id, 500m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteRangeAsync(new[] { debt1.Id, debt2.Id });

            using var checkCtx = _factory.CreateDbContext();
            var raws = await checkCtx.Transactions
                .Where(t => new[] { debt1.Id, debt2.Id, repayment1.Id, repayment2.Id }.Contains(t.Id))
                .ToListAsync();
            raws.Should().HaveCount(4);
            raws.Should().OnlyContain(t => t.IsDeleted);

            // DebtPayment остаются в БД для корректного восстановления через RestoreAsync
            var debtPayments = await checkCtx.DebtPayments
                .Where(dp => dp.DebtTransactionId == debt1.Id || dp.DebtTransactionId == debt2.Id)
                .ToListAsync();
            debtPayments.Should().HaveCount(2);
        }

        [Fact]
        public async Task DeleteRangeAsync_Repayments_RecalculatesDebtStatuses()
        {
            var debt1 = CreateDebt(OperationType.Expense, 1000m, "-1");
            var debt2 = CreateDebt(OperationType.Expense, 2000m, "-2");
            var repayment1 = await _debtService.RepayAsync(debt1.Id, 1000m, PaymentType.Cash, DateTime.Today);
            var repayment2 = await _debtService.RepayAsync(debt2.Id, 2000m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteRangeAsync(new[] { repayment1.Id, repayment2.Id });

            using var checkCtx = _factory.CreateDbContext();
            var rawDebt1 = await checkCtx.Transactions.FindAsync(debt1.Id);
            var rawDebt2 = await checkCtx.Transactions.FindAsync(debt2.Id);
            rawDebt1.Should().NotBeNull();
            rawDebt2.Should().NotBeNull();
            rawDebt1!.DebtStatus.Should().Be(DebtStatus.Active);
            rawDebt2!.DebtStatus.Should().Be(DebtStatus.Active);
        }

        // ─────────────────────────────────────────
        // RestoreRangeAsync (массовое восстановление одним контекстом)
        // ─────────────────────────────────────────

        [Fact]
        public async Task RestoreRangeAsync_SetsIsDeletedFalse()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t1 = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            var t2 = TestDatabase.SeedTransaction(_ctx, cat.Id, 200m);
            var t3 = TestDatabase.SeedTransaction(_ctx, cat.Id, 300m);

            await _svc.DeleteRangeAsync(new[] { t1.Id, t2.Id, t3.Id });
            await _svc.RestoreRangeAsync(new[] { t1.Id, t2.Id, t3.Id });

            using var checkCtx = _factory.CreateDbContext();
            var raws = await checkCtx.Transactions
                .Where(t => new[] { t1.Id, t2.Id, t3.Id }.Contains(t.Id))
                .ToListAsync();
            raws.Should().HaveCount(3);
            raws.Should().OnlyContain(t => !t.IsDeleted);
        }

        [Fact]
        public async Task RestoreRangeAsync_EmptyList_DoesNothing()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            await _svc.DeleteAsync(t.Id);

            await _svc.RestoreRangeAsync(Array.Empty<int>());

            using var checkCtx = _factory.CreateDbContext();
            var raw = await checkCtx.Transactions.FindAsync(t.Id);
            raw.Should().NotBeNull();
            raw!.IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task RestoreRangeAsync_SkipsUnknownIds()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = TestDatabase.SeedTransaction(_ctx, cat.Id, 100m);
            await _svc.DeleteAsync(t.Id);

            await _svc.RestoreRangeAsync(new[] { t.Id, 999999 });

            using var checkCtx = _factory.CreateDbContext();
            var raw = await checkCtx.Transactions.FindAsync(t.Id);
            raw.Should().NotBeNull();
            raw!.IsDeleted.Should().BeFalse();
        }

        [Fact]
        public async Task RestoreRangeAsync_CreditCardPurchase_RestoresPurchases()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var t1 = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка 1"
            });
            var t2 = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка 2"
            });

            await _svc.DeleteRangeAsync(new[] { t1.Id, t2.Id });
            await _svc.RestoreRangeAsync(new[] { t1.Id, t2.Id });

            using var checkCtx = _factory.CreateDbContext();
            var purchases = await checkCtx.CreditCardPurchases
                .Where(p => p.TransactionId == t1.Id || p.TransactionId == t2.Id)
                .ToListAsync();
            purchases.Should().HaveCount(2);
            purchases.Should().OnlyContain(p => p.RemainingDebt == p.Amount);
        }

        [Fact]
        public async Task RestoreRangeAsync_CreditCardRepayments_RestoresCreditCardPaymentsFifo()
        {
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });
            var r1 = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение 1"
            });
            var r2 = await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card.Id,
                Amount = 1000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение 2"
            });

            await _svc.DeleteRangeAsync(new[] { r1.Id, r2.Id });

            using var afterDeleteCtx = _factory.CreateDbContext();
            var purchaseAfterDelete = await afterDeleteCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseAfterDelete.RemainingDebt.Should().Be(5000m);

            await _svc.RestoreRangeAsync(new[] { r1.Id, r2.Id });

            using var checkCtx = _factory.CreateDbContext();

            var restoredRepayments = await checkCtx.Transactions
                .Where(t => t.Id == r1.Id || t.Id == r2.Id)
                .ToListAsync();
            restoredRepayments.Should().OnlyContain(t => !t.IsDeleted);

            // Погашения распределены заново по FIFO: RemainingDebt = 5000 − 2000 − 1000
            var purchaseAfterRestore = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseAfterRestore.RemainingDebt.Should().Be(2000m);

            var creditCardPayments = await checkCtx.CreditCardPayments
                .Where(ccp => ccp.RepaymentTransactionId == r1.Id || ccp.RepaymentTransactionId == r2.Id)
                .ToListAsync();
            creditCardPayments.Should().HaveCount(2);
            creditCardPayments.Sum(ccp => ccp.Amount).Should().Be(3000m);
        }

        [Fact]
        public async Task RestoreRangeAsync_Debt_RestoresRepaymentsAndRecalculatesStatuses()
        {
            var debt1 = CreateDebt(OperationType.Income, 1000m, "-1");
            var debt2 = CreateDebt(OperationType.Expense, 2000m, "-2");
            var repayment1 = await _debtService.RepayAsync(debt1.Id, 1000m, PaymentType.Cash, DateTime.Today);
            var repayment2 = await _debtService.RepayAsync(debt2.Id, 2000m, PaymentType.Cash, DateTime.Today);

            await _svc.DeleteRangeAsync(new[] { debt1.Id, debt2.Id });
            await _svc.RestoreRangeAsync(new[] { debt1.Id, debt2.Id });

            using var checkCtx = _factory.CreateDbContext();
            var raws = await checkCtx.Transactions
                .Where(t => new[] { debt1.Id, debt2.Id, repayment1.Id, repayment2.Id }.Contains(t.Id))
                .ToListAsync();
            raws.Should().HaveCount(4);
            raws.Should().OnlyContain(t => !t.IsDeleted);

            var rawDebt1 = await checkCtx.Transactions.FindAsync(debt1.Id);
            var rawDebt2 = await checkCtx.Transactions.FindAsync(debt2.Id);
            rawDebt1.Should().NotBeNull();
            rawDebt2.Should().NotBeNull();
            rawDebt1!.DebtStatus.Should().Be(DebtStatus.Repaid);
            rawDebt2!.DebtStatus.Should().Be(DebtStatus.Repaid);

            var debtPayments = await checkCtx.DebtPayments
                .Where(dp => dp.DebtTransactionId == debt1.Id || dp.DebtTransactionId == debt2.Id)
                .ToListAsync();
            debtPayments.Should().HaveCount(2);
        }

        [Fact]
        public async Task RestoreRangeAsync_DebtWithRepaymentInSameBatch_RestoresOnce()
        {
            var debt = CreateDebt(OperationType.Expense, 1000m);
            var repayment = await _debtService.RepayAsync(debt.Id, 1000m, PaymentType.Cash, DateTime.Today);

            // В пакете и долг, и его погашение: погашение восстанавливается веткой долга,
            // повторная обработка не должна задвоить связи
            await _svc.DeleteRangeAsync(new[] { debt.Id, repayment.Id });
            await _svc.RestoreRangeAsync(new[] { debt.Id, repayment.Id });

            using var checkCtx = _factory.CreateDbContext();

            var rawDebt = await checkCtx.Transactions.FindAsync(debt.Id);
            rawDebt.Should().NotBeNull();
            rawDebt!.IsDeleted.Should().BeFalse();
            rawDebt.DebtStatus.Should().Be(DebtStatus.Repaid);

            var rawRepayment = await checkCtx.Transactions.FindAsync(repayment.Id);
            rawRepayment.Should().NotBeNull();
            rawRepayment!.IsDeleted.Should().BeFalse();

            var debtPayments = await checkCtx.DebtPayments
                .Where(dp => dp.DebtTransactionId == debt.Id)
                .ToListAsync();
            debtPayments.Should().HaveCount(1);
            debtPayments[0].Amount.Should().Be(1000m);
        }

        // ─────────────────────────────────────────
        // Точность decimal (этап 2.16)
        // ─────────────────────────────────────────

        [Fact]
        public async Task GetPeriodTotalsAsync_PreservesDecimalPrecision()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 5, 10);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 0.1m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 0.2m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 0.3m, OperationType.Expense, date: day);

            var (income, expense, _, _) = await _svc.GetPeriodTotalsAsync(day, day);

            income.Should().Be(0.3m);
            expense.Should().Be(0.3m);
        }

        [Fact]
        public async Task GetDailyTotalsAsync_PreservesDecimalPrecision()
        {
            var expCat = TestDatabase.SeedExpenseCategory(_ctx);
            var day = new DateTime(2025, 5, 11);

            TestDatabase.SeedTransaction(_ctx, expCat.Id, 0.1m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, expCat.Id, 0.2m, OperationType.Expense, date: day);

            var daily = await _svc.GetDailyTotalsAsync(day, day);

            daily.Should().ContainSingle(d => d.Date == day && d.Expense == 0.3m);
        }

        [Fact]
        public async Task GetTopCategoriesAsync_PreservesDecimalPrecision()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx, "Копейки");
            var day = new DateTime(2025, 5, 12);

            TestDatabase.SeedTransaction(_ctx, cat.Id, 0.1m, OperationType.Expense, date: day);
            TestDatabase.SeedTransaction(_ctx, cat.Id, 0.2m, OperationType.Expense, date: day);

            var top = await _svc.GetTopCategoriesAsync(day, day, OperationType.Expense, 5);

            top.Should().ContainSingle(t => t.Name == "Копейки" && t.Total == 0.3m);
        }

        [Fact]
        public async Task GetPeriodTotalsAsync_LargeAmounts_DoesNotLosePrecision()
        {
            var incCat = TestDatabase.SeedIncomeCategory(_ctx);
            var day = new DateTime(2025, 5, 13);

            TestDatabase.SeedTransaction(_ctx, incCat.Id, 9_999_999_999.99m, OperationType.Income, date: day);
            TestDatabase.SeedTransaction(_ctx, incCat.Id, 0.01m, OperationType.Income, date: day);

            var (income, _, _, _) = await _svc.GetPeriodTotalsAsync(day, day);

            income.Should().Be(10_000_000_000.00m);
        }

        [Fact]
        public async Task AddAsync_TooLongDescription_ThrowsArgumentException()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);

            Func<Task> act = async () => await _svc.AddAsync(new Transaction
            {
                CategoryId  = cat.Id,
                Amount      = 500m,
                Type        = OperationType.Expense,
                Date        = DateTime.Today,
                Description = new string('X', 501)
            });

            await act.Should().ThrowAsync<ArgumentException>();
        }

        [Fact]
        public async Task UpdateAsync_TooLongDescription_ThrowsArgumentException()
        {
            var cat = TestDatabase.SeedExpenseCategory(_ctx);
            var t = await _svc.AddAsync(new Transaction
            {
                CategoryId  = cat.Id,
                Amount      = 500m,
                Type        = OperationType.Expense,
                Date        = DateTime.Today,
                Description = "Короткое"
            });
            t.Description = new string('X', 501);

            Func<Task> act = async () => await _svc.UpdateAsync(t);

            await act.Should().ThrowAsync<ArgumentException>();
        }

        // ─────────────────────────────────────────
        // Пополнение кредитной карты (доход на карту)
        // ─────────────────────────────────────────

        [Fact]
        public async Task AddAsync_IncomeOnCreditCard_ReducesDebtAndDistributesFifo()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var replenishment = await _svc.AddAsync(new Transaction
            {
                CategoryId = incomeCategory.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Income,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Пополнение карты"
            });

            var debt = await _creditCardService.GetCurrentDebtAsync(card.Id);
            debt.Should().Be(3000m);

            using var checkCtx = _factory.CreateDbContext();

            // Пополнение не создаёт покупку...
            var incomePurchase = await checkCtx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == replenishment.Id);
            incomePurchase.Should().BeNull();

            // ...но распределяется по покупкам FIFO, как погашение
            var payment = await checkCtx.CreditCardPayments
                .FirstOrDefaultAsync(p => p.RepaymentTransactionId == replenishment.Id);
            payment.Should().NotBeNull();
            payment!.Amount.Should().Be(2000m);

            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(3000m);

            var updatedCard = await checkCtx.CreditCards.FindAsync(card.Id);
            updatedCard!.LastPaymentDate.Should().NotBeNull();
        }

        [Fact]
        public async Task AddAsync_IncomeOnCreditCard_ExceedsDebt_ThrowsInvalidOperationException()
        {
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            Func<Task> act = async () => await _svc.AddAsync(new Transaction
            {
                CategoryId = incomeCategory.Id,
                CreditCardId = card.Id,
                Amount = 1000m,
                Type = OperationType.Income,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Пополнение без долга"
            });

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*пополнения превышает текущий долг*");
        }

        [Fact]
        public async Task AddAsync_IncomeOnCreditCard_InactiveCard_ThrowsInvalidOperationException()
        {
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m, initialDebt: 5000m);
            card.IsActive = false;
            _ctx.SaveChanges();

            Func<Task> act = async () => await _svc.AddAsync(new Transaction
            {
                CategoryId = incomeCategory.Id,
                CreditCardId = card.Id,
                Amount = 1000m,
                Type = OperationType.Income,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Пополнение неактивной карты"
            });

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*неактивную карту*");
        }

        [Fact]
        public async Task DeleteAsync_IncomeOnCreditCard_RestoresDebtAndRemainingDebt()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var replenishment = await _svc.AddAsync(new Transaction
            {
                CategoryId = incomeCategory.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Income,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Пополнение карты"
            });

            await _svc.DeleteAsync(replenishment.Id);

            var debt = await _creditCardService.GetCurrentDebtAsync(card.Id);
            debt.Should().Be(5000m);

            using var checkCtx = _factory.CreateDbContext();
            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(5000m);

            var payments = await checkCtx.CreditCardPayments
                .Where(p => p.RepaymentTransactionId == replenishment.Id)
                .ToListAsync();
            payments.Should().BeEmpty();
        }

        [Fact]
        public async Task RestoreAsync_IncomeOnCreditCard_RedistributesToPurchases()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var purchase = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            var replenishment = await _svc.AddAsync(new Transaction
            {
                CategoryId = incomeCategory.Id,
                CreditCardId = card.Id,
                Amount = 2000m,
                Type = OperationType.Income,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Пополнение карты"
            });

            await _svc.DeleteAsync(replenishment.Id);
            await _svc.RestoreAsync(replenishment.Id);

            var debt = await _creditCardService.GetCurrentDebtAsync(card.Id);
            debt.Should().Be(3000m);

            using var checkCtx = _factory.CreateDbContext();
            var purchaseFromDb = await checkCtx.CreditCardPurchases
                .FirstAsync(p => p.TransactionId == purchase.Id);
            purchaseFromDb.RemainingDebt.Should().Be(3000m);

            var payment = await checkCtx.CreditCardPayments
                .FirstOrDefaultAsync(p => p.RepaymentTransactionId == replenishment.Id);
            payment.Should().NotBeNull();
            payment!.Amount.Should().Be(2000m);
        }

        [Fact]
        public async Task UpdateAsync_FromCreditCardPurchaseToIncome_RemovesPurchase()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var card = TestDatabase.SeedCreditCard(_ctx, limit: 50000m);

            var transaction = await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Кредитная покупка"
            });

            transaction.Type = OperationType.Income;
            transaction.CategoryId = incomeCategory.Id;
            await _svc.UpdateAsync(transaction);

            using var checkCtx = _factory.CreateDbContext();
            var purchase = await checkCtx.CreditCardPurchases
                .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id);
            purchase.Should().BeNull();
        }

        [Fact]
        public async Task Filter_ByCreditCardId_ReturnsAllOperationsOfThatCard()
        {
            var category = TestDatabase.SeedExpenseCategory(_ctx);
            var incomeCategory = TestDatabase.SeedIncomeCategory(_ctx);
            var repaymentCategory = _ctx.Categories.First(c => c.Name == CreditCardService.RepaymentCategoryName);
            var card1 = TestDatabase.SeedCreditCard(_ctx, name: "Карта 1", limit: 50000m);
            var card2 = TestDatabase.SeedCreditCard(_ctx, name: "Карта 2", limit: 50000m);

            // Покупка, пополнение и погашение по первой карте
            await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card1.Id,
                Amount = 5000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Покупка с первой карты"
            });
            await _svc.AddAsync(new Transaction
            {
                CategoryId = incomeCategory.Id,
                CreditCardId = card1.Id,
                Amount = 1000m,
                Type = OperationType.Income,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Пополнение первой карты"
            });
            await _svc.AddAsync(new Transaction
            {
                CategoryId = repaymentCategory.Id,
                CreditCardId = card1.Id,
                Amount = 2000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Погашение первой карты"
            });

            // Покупка по второй карте и операция без карты
            await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                CreditCardId = card2.Id,
                Amount = 3000m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.CreditCard,
                Date = DateTime.Today,
                Description = "Покупка со второй карты"
            });
            await _svc.AddAsync(new Transaction
            {
                CategoryId = category.Id,
                Amount = 500m,
                Type = OperationType.Expense,
                PaymentType = PaymentType.Cash,
                Date = DateTime.Today,
                Description = "Обычный расход"
            });

            var result = await _svc.GetTransactionsAsync(
                new TransactionFilterParameters { CreditCardId = card1.Id });

            result.Should().HaveCount(3);
            result.Should().OnlyContain(t => t.CreditCardId == card1.Id);
            result.Should().Contain(t => t.Description == "Пополнение первой карты");
            result.Should().Contain(t => t.Description == "Погашение первой карты");
        }
    }
}

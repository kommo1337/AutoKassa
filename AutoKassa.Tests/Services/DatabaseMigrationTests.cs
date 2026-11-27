using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class DatabaseMigrationTests : IDisposable
    {
        private const string IncomePurchaseFixSource = "20260704233933_CreditCardPaymentNavigationFix";

        private static readonly string[] SupportedMigrations =
        {
            "20260107002354_InitialCreate",
            "20260107102336_AddDefaultOperationSettings",
            "20260222230258_AddPaymentTypeAndCategoryColor",
            "20260315080259_AddCategorySortOrder",
            "20260406233302_AddInitialBalance",
            "20260412224419_AddDefaultPaymentType",
            "20260605080714_Net10Migration",
            "20260614121314_AddCreditCardSupport",
            "20260614134050_FixCreditCardPendingModel",
            "20260628173613_AddDebtSupport",
            "20260704210407_AddCreditCardPayments",
            "20260704223625_CreditCardPaymentCascadeDelete",
            IncomePurchaseFixSource,
            "20260731181733_AddTransactionsFts",
            "20260820203856_FixIncomeCreditCardPurchases",
            "20261108164216_AddYandexDiskBackupSettings",
            "20261126083245_AddAppSettingsVersion",
            "20261126104050_AddCounterpartyVersion",
            "20261126203841_AddDebtWorkspaceAndReceipts",
            "20261127151213_AddDebtPaymentCascadeTracking"
        };

        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"autokassa-migrations-{Guid.NewGuid():N}.db");

        public static IEnumerable<object[]> HistoricalMigrations => SupportedMigrations.Select(x => new object[] { x });

        [Fact]
        public void RuntimeMigrations_MatchSupportedManifest()
        {
            using var context = CreateContext();
            context.Database.GetMigrations().Should().Equal(SupportedMigrations);
        }

        [Theory]
        [MemberData(nameof(HistoricalMigrations))]
        public async Task Upgrade_FromEverySupportedMigration_PreservesDataAndCreatesConsistentFts(string sourceMigration)
        {
            await using (var context = CreateContext())
            {
                await context.Database.MigrateAsync();
                await context.Database.MigrateAsync(sourceMigration);
            }

            var hasPaymentType = string.CompareOrdinal(sourceMigration, "20260222230258_AddPaymentTypeAndCategoryColor") >= 0;
            var hasDebtStatus = string.CompareOrdinal(sourceMigration, "20260628173613_AddDebtSupport") >= 0;
            await ExecuteAsync(
                "INSERT INTO Transactions (Date, Amount, Type, CategoryId, Description, CreatedAt, IsDeleted" +
                (hasPaymentType ? ", PaymentType" : "") + (hasDebtStatus ? ", DebtStatus" : "") + ") " +
                "VALUES ('2026-01-01', 100, 2, 5, 'Исторический ремонт', '2026-01-01', 0" +
                (hasPaymentType ? ", 1" : "") + (hasDebtStatus ? ", 0" : "") + ");");

            await using (var context = CreateContext())
            {
                await context.Database.MigrateAsync();
                (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
                (await context.Transactions.SingleAsync(t => t.Description == "Исторический ремонт")).Amount.Should().Be(100m);
            }

            await using (var repeated = CreateContext())
            {
                await repeated.Database.MigrateAsync();
            }

            (await ScalarAsync<long>("SELECT COUNT(*) FROM TransactionsFts WHERE Description = 'Исторический ремонт';")).Should().Be(1);
            (await ScalarAsync<long>(
                "SELECT COUNT(*) FROM Transactions t LEFT JOIN TransactionsFts f ON f.rowid = t.Id " +
                "WHERE f.rowid IS NULL OR f.Description IS NOT t.Description;")).Should().Be(0);
            await AssertIntegrityAsync();
        }

        [Fact]
        public async Task Upgrade_WithCreditCardHistory_FixesIncomePurchasesAndSupportsFtsCrud()
        {
            await using (var context = CreateContext())
            {
                await context.Database.MigrateAsync(IncomePurchaseFixSource);

                var card = new CreditCard { Name = "Историческая карта", Limit = 1000m, IsActive = true, CreatedAt = DateTime.Today };
                context.CreditCards.Add(card);
                await context.SaveChangesAsync();
                await ExecuteAsync($"INSERT INTO Transactions (Date, Amount, Type, PaymentType, CategoryId, CreditCardId, Description, CreatedAt, IsDeleted, DebtStatus) VALUES ('2026-01-01', 100, 1, 3, 5, {card.Id}, 'Пополнение', '2026-01-01', 0, 0), ('2026-01-01', 500, 2, 3, 5, {card.Id}, 'Покупка', '2026-01-01', 0, 0), ('2026-01-01', 100, 2, 3, 11, {card.Id}, 'Погашение', '2026-01-01', 0, 0);");
                var income = new Transaction { Id = await ScalarAsync<int>("SELECT Id FROM Transactions WHERE Description = 'Пополнение'"), Date = DateTime.Today };
                var purchaseTransaction = new Transaction { Id = await ScalarAsync<int>("SELECT Id FROM Transactions WHERE Description = 'Покупка'"), Date = DateTime.Today };
                var repayment = new Transaction { Id = await ScalarAsync<int>("SELECT Id FROM Transactions WHERE Description = 'Погашение'") };

                var incomePurchase = new CreditCardPurchase { CreditCardId = card.Id, TransactionId = income.Id, Amount = 100m, RemainingDebt = 100m, PurchaseDate = income.Date };
                var purchase = new CreditCardPurchase { CreditCardId = card.Id, TransactionId = purchaseTransaction.Id, Amount = 500m, RemainingDebt = 400m, PurchaseDate = purchaseTransaction.Date };
                context.CreditCardPurchases.AddRange(incomePurchase, purchase);
                await context.SaveChangesAsync();
                context.CreditCardPayments.Add(new CreditCardPayment { RepaymentTransactionId = repayment.Id, CreditCardPurchaseId = incomePurchase.Id, Amount = 100m });
                await context.SaveChangesAsync();
            }

            await using (var context = CreateContext())
            {
                await context.Database.MigrateAsync();
                (await context.CreditCardPurchases.Include(p => p.Transaction).SingleAsync()).Transaction.Type.Should().Be(OperationType.Expense);
                (await context.CreditCardPayments.CountAsync()).Should().Be(0);

                var transaction = await context.Transactions.SingleAsync(t => t.Description == "Покупка");
                transaction.Description = "Замена колёс";
                await context.SaveChangesAsync();
            }

            (await ScalarAsync<long>("SELECT COUNT(*) FROM TransactionsFts WHERE TransactionsFts MATCH 'замена*';")).Should().Be(1);
            (await ScalarAsync<long>("SELECT COUNT(*) FROM TransactionsFts WHERE TransactionsFts MATCH 'покупка*';")).Should().Be(0);
            await AssertIntegrityAsync();
        }

        [Fact]
        public async Task DecimalMaximum_RoundTripsExactlyOnFileDatabase()
        {
            await using (var context = CreateContext())
            {
                await context.Database.MigrateAsync();
                context.Transactions.AddRange(
                    new Transaction { Date = DateTime.Today, Amount = FinancialLimits.MaxAmount, Type = OperationType.Income, CategoryId = 1, CreatedAt = DateTime.Now },
                    new Transaction { Date = DateTime.Today, Amount = 0.01m, Type = OperationType.Income, CategoryId = 1, CreatedAt = DateTime.Now });
                await context.SaveChangesAsync();
            }

            await using var verification = CreateContext();
            var amounts = await verification.Transactions.Select(t => t.Amount).ToListAsync();
            amounts.Should().Contain(FinancialLimits.MaxAmount).And.Contain(0.01m);
            amounts.Sum().Should().Be(FinancialLimits.MaxAmount + 0.01m);
        }

        private AppDbContext CreateContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=false")
            .Options);

        private static Transaction CreateTransaction(decimal amount, OperationType type, CreditCard card, string description) => new()
        {
            Date = DateTime.Today,
            Amount = amount,
            Type = type,
            PaymentType = PaymentType.CreditCard,
            CategoryId = 5,
            CreditCardId = card.Id,
            Description = description,
            CreatedAt = DateTime.Now
        };

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=false");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        private async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=false");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (T)Convert.ChangeType(await command.ExecuteScalarAsync(), typeof(T))!;
        }

        private async Task AssertIntegrityAsync()
        {
            (await ScalarAsync<string>("PRAGMA integrity_check;")).Should().Be("ok");
            (await ScalarAsync<long>("SELECT COUNT(*) FROM pragma_foreign_key_check;")).Should().Be(0);
        }

        public void Dispose()
        {
            foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
        }
    }
}

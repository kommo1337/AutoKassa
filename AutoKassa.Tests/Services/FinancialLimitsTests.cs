using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class FinancialLimitsTests : IDisposable
    {
        private readonly TestDbContextFactory _factory;
        private readonly Microsoft.Data.Sqlite.SqliteConnection _connection;

        public FinancialLimitsTests()
        {
            (_factory, _connection) = TestDatabase.CreateWithFactory();
        }

        [Fact]
        public async Task TransactionService_AcceptsMaximumAndRejectsNextKopeck()
        {
            var service = new TransactionService(_factory);
            var maximum = CreateTransaction(FinancialLimits.MaxAmount);
            var aboveMaximum = CreateTransaction(FinancialLimits.MaxAmount + 0.01m);

            var saved = await service.AddAsync(maximum);
            var addAboveMaximum = () => service.AddAsync(aboveMaximum);

            saved.Amount.Should().Be(FinancialLimits.MaxAmount);
            await addAboveMaximum.Should().ThrowAsync<ArgumentException>();
        }

        [Fact]
        public async Task TransactionService_UpdateRejectsAmountAboveMaximum()
        {
            var service = new TransactionService(_factory);
            var transaction = await service.AddAsync(CreateTransaction(100m));
            transaction.Amount = FinancialLimits.MaxAmount + 0.01m;

            var update = () => service.UpdateAsync(transaction);

            await update.Should().ThrowAsync<ArgumentException>();
        }

        [Fact]
        public async Task CreditCardService_RejectsLimitAndInitialDebtAboveMaximum()
        {
            var service = new CreditCardService(_factory, new ReferenceDataCache(_factory, new DataChangeService()));
            var invalidLimit = new CreditCard { Name = "Карта", Limit = FinancialLimits.MaxAmount + 0.01m };
            var invalidDebt = new CreditCard { Name = "Карта", Limit = 100m, InitialDebt = FinancialLimits.MaxAmount + 0.01m };

            var createInvalidLimit = () => service.CreateAsync(invalidLimit);
            var createInvalidDebt = () => service.CreateAsync(invalidDebt);

            await createInvalidLimit.Should().ThrowAsync<ArgumentException>();
            await createInvalidDebt.Should().ThrowAsync<ArgumentException>();
        }

        [Fact]
        public async Task SettingsService_RejectsAmountAboveMaximum()
        {
            var service = new SettingsService(_factory);
            var settings = service.GetSettings();
            settings.CreditCardLimit = FinancialLimits.MaxAmount + 0.01m;

            var save = () => service.SaveSettingsAsync(settings);

            await save.Should().ThrowAsync<ArgumentException>();
        }

        private static Transaction CreateTransaction(decimal amount) => new()
        {
            Date = DateTime.Today,
            Amount = amount,
            Type = OperationType.Expense,
            PaymentType = PaymentType.Cash,
            CategoryId = 5
        };

        public void Dispose() => _connection.Dispose();
    }
}

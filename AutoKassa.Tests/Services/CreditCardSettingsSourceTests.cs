using AutoKassa.Models;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class CreditCardSettingsSourceTests : IDisposable
    {
        private readonly TestDbContextFactory _factory;
        private readonly Microsoft.Data.Sqlite.SqliteConnection _connection;

        public CreditCardSettingsSourceTests()
        {
            (_factory, _connection) = TestDatabase.CreateWithFactory();
        }

        [Fact]
        public async Task UpdateAsync_PersistsLastPaymentDate()
        {
            var service = CreateCardService();
            var card = await service.CreateAsync(new CreditCard { Name = "Карта", Limit = 10000m });
            card.LastPaymentDate = new DateTime(2026, 10, 15);

            await service.UpdateAsync(card);

            using var context = _factory.CreateDbContext();
            (await context.CreditCards.SingleAsync()).LastPaymentDate.Should().Be(card.LastPaymentDate);
        }

        [Fact]
        public async Task SaveSettingsAsync_DoesNotOverwriteIndependentCreditCard()
        {
            var cardService = CreateCardService();
            var card = await cardService.CreateAsync(new CreditCard
            {
                Name = "Независимая карта",
                Limit = 75000m,
                InitialDebt = 1000m,
                PaymentDay = 25,
                MinimumPaymentPercent = 8m
            });
            card.IsActive = false;
            await cardService.UpdateAsync(card);
            var settingsService = new SettingsService(_factory);
            var settings = settingsService.GetSettings();
            settings.CreditCardLimit = 0;
            settings.CreditCardCurrentDebt = 0;

            await settingsService.SaveSettingsAsync(settings);

            using var context = _factory.CreateDbContext();
            var stored = await context.CreditCards.SingleAsync();
            stored.Name.Should().Be("Независимая карта");
            stored.Limit.Should().Be(75000m);
            stored.InitialDebt.Should().Be(1000m);
            stored.PaymentDay.Should().Be(25);
            stored.MinimumPaymentPercent.Should().Be(8m);
            stored.IsActive.Should().BeFalse();
        }

        private CreditCardService CreateCardService() => new(_factory, new ReferenceDataCache(_factory, new DataChangeService()));

        public void Dispose() => _connection.Dispose();
    }
}

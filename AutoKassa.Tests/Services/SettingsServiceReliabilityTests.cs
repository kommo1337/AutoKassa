using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Services.Settings;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class SettingsServiceReliabilityTests : IDisposable
    {
        private readonly TestDbContextFactory _factory;
        private readonly SqliteConnection _connection;
        private readonly SettingsService _service;

        public SettingsServiceReliabilityTests()
        {
            (_factory, _connection) = TestDatabase.CreateWithFactory();
            _service = new SettingsService(_factory);
        }

        [Fact]
        public async Task SaveSettingsAsync_RejectsNonCanonicalId()
        {
            var settings = _service.GetSettings();
            settings.Id = 2;

            var save = () => _service.SaveSettingsAsync(settings);

            await save.Should().ThrowAsync<ArgumentException>();
            using var context = _factory.CreateDbContext();
            (await context.AppSettings.CountAsync()).Should().Be(1);
            (await context.AppSettings.SingleAsync()).Id.Should().Be(1);
        }

        [Fact]
        public async Task ResetToDefaultsAsync_ColdCache_PreservesSecurityAndPublishesValidSettings()
        {
            await _service.ResetToDefaultsAsync();

            var settings = _service.GetSettings();
            settings.Id.Should().Be(1);
            settings.PasswordHash.Should().NotBeNull();
            settings.AutoLockTimeout.Should().Be(10);
        }

        [Fact]
        public async Task ImportSettingsAsync_EmptyDocument_MergesWithoutResettingValues()
        {
            var settings = _service.GetSettings();
            settings.AutoLockEnabled = true;
            settings.ConfirmDelete = true;
            settings.RequirePasswordOnStartup = true;
            settings.AutoLockTimeout = 45;
            await _service.SaveSettingsAsync(settings);

            (await ImportJsonAsync("{}")).Should().BeTrue();

            var imported = _service.GetSettings();
            imported.AutoLockEnabled.Should().BeTrue();
            imported.ConfirmDelete.Should().BeTrue();
            imported.RequirePasswordOnStartup.Should().BeTrue();
            imported.AutoLockTimeout.Should().Be(45);
        }

        [Fact]
        public async Task ImportSettingsAsync_NewerSchema_IsRejectedWithoutMutation()
        {
            var before = _service.GetSettings().AutoLockTimeout;

            (await ImportJsonAsync("{\"SchemaVersion\":2,\"AutoLockTimeout\":55}")).Should().BeFalse();

            _service.GetSettings().AutoLockTimeout.Should().Be(before);
        }

        [Fact]
        public async Task ImportSettingsAsync_InvalidPeriodAndPaymentType_UsesDomainDefaults()
        {
            (await ImportJsonAsync("{\"DefaultPeriodFilter\":\"NotAPeriod\",\"DefaultPaymentType\":4}")).Should().BeTrue();

            _service.GetSettings().DefaultPeriodFilter.Should().Be("Month");
            _service.GetSettings().DefaultPaymentType.Should().Be(1);
        }

        [Fact]
        public async Task ExportImport_DefaultCategories_RoundTripsByNameAndOmitsLegacyFields()
        {
            var settings = _service.GetSettings();
            settings.DefaultIncomeCategoryId = 1;
            settings.DefaultExpenseCategoryId = 5;
            await _service.SaveSettingsAsync(settings);
            var path = Path.Combine(Path.GetTempPath(), $"autokassa-settings-{Guid.NewGuid():N}.json");
            try
            {
                (await _service.ExportSettingsAsync(path)).Should().BeTrue();
                var json = await File.ReadAllTextAsync(path);
                using var document = System.Text.Json.JsonDocument.Parse(json);
                document.RootElement.GetProperty("DefaultIncomeCategory").GetString().Should().Be("Ремонт авто");
                document.RootElement.GetProperty("DefaultExpenseCategory").GetString().Should().Be("Запчасти");
                document.RootElement.GetProperty("SchemaVersion").GetInt32().Should().Be(1);
                json.Should().NotContain("CreditCardLimit").And.NotContain("PasswordExpireDays").And.NotContain("WindowWidth");

                settings = _service.GetSettings();
                settings.DefaultIncomeCategoryId = null;
                settings.DefaultExpenseCategoryId = null;
                await _service.SaveSettingsAsync(settings);
                (await _service.ImportSettingsAsync(path)).Should().BeTrue();

                _service.GetSettings().DefaultIncomeCategoryId.Should().Be(1);
                _service.GetSettings().DefaultExpenseCategoryId.Should().Be(5);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public async Task PointUpdates_WhenParallel_DoNotLoseIndependentChanges()
        {
            await Task.WhenAll(_service.SetThemeAsync("Dark"), _service.SetAutoLockTimeoutAsync(30));

            _service.GetTheme().Should().Be("Dark");
            _service.GetAutoLockTimeout().Should().Be(30);
            using var context = _factory.CreateDbContext();
            var stored = await context.AppSettings.SingleAsync();
            stored.Theme.Should().Be("Dark");
            stored.AutoLockTimeout.Should().Be(30);
        }

        [Fact]
        public async Task SaveSettingsAsync_StaleSnapshot_IsRejectedInsteadOfOverwritingNewerChanges()
        {
            var mapper = new SettingsMapper();
            var current = _service.GetSettings();
            var first = mapper.Clone(current);
            var stale = mapper.Clone(current);
            first.Theme = "Dark";
            stale.AutoLockTimeout = 30;

            await _service.SaveSettingsAsync(first);
            var saveStale = () => _service.SaveSettingsAsync(stale);

            await saveStale.Should().ThrowAsync<DbUpdateConcurrencyException>();
            _service.GetTheme().Should().Be("Dark");
            _service.GetAutoLockTimeout().Should().Be(current.AutoLockTimeout);
        }

        [Fact]
        public async Task SaveSettingsAsync_WhenDatabaseFails_DoesNotPublishUnsavedCache()
        {
            var factory = new FailingDbContextFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
            var service = new SettingsService(factory);
            var before = service.GetSettings().AutoLockTimeout;
            var updated = new AppSettings
            {
                Id = 1,
                PasswordHash = string.Empty,
                AutoLockTimeout = 55,
                DefaultPeriodFilter = "Month",
                Theme = "Light",
                BackupFrequency = "Weekly",
                Language = "ru-RU"
            };
            factory.ThrowOnSave = true;

            var save = () => service.SaveSettingsAsync(updated);

            await save.Should().ThrowAsync<DbUpdateException>();
            service.GetSettings().AutoLockTimeout.Should().Be(before);
            using var context = _factory.CreateDbContext();
            (await context.AppSettings.SingleAsync()).AutoLockTimeout.Should().Be(before);
        }

        [Fact]
        public void SanitizeBackupPath_RejectsUserProfileSiblingAndAllowsChild()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var sibling = root.TrimEnd(Path.DirectorySeparatorChar) + "-a05-sibling";

            SettingsService.SanitizeBackupPath(sibling).Should().BeNull();
            SettingsService.SanitizeBackupPath(Path.Combine(root, "backups")).Should().NotBeNull();
        }

        private async Task<bool> ImportJsonAsync(string json)
        {
            var path = Path.Combine(Path.GetTempPath(), $"autokassa-settings-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(path, json);
            try
            {
                return await _service.ImportSettingsAsync(path);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        public void Dispose() => _connection.Dispose();

        private sealed class FailingDbContextFactory : IDbContextFactory<AppDbContext>
        {
            private readonly DbContextOptions<AppDbContext> _options;
            public FailingDbContextFactory(DbContextOptions<AppDbContext> options) => _options = options;
            public bool ThrowOnSave { get; set; }
            public AppDbContext CreateDbContext() => ThrowOnSave ? new FailingDbContext(_options) : new AppDbContext(_options);
        }

        private sealed class FailingDbContext : AppDbContext
        {
            public FailingDbContext(DbContextOptions<AppDbContext> options) : base(options) { }
            public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => throw new DbUpdateException();
        }
    }
}

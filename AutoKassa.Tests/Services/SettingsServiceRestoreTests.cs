using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class SettingsServiceRestoreTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"autokassa-restore-{Guid.NewGuid():N}");
        private readonly string _livePath;
        private readonly string _backupPath;

        public SettingsServiceRestoreTests()
        {
            Directory.CreateDirectory(_directory);
            _livePath = Path.Combine(_directory, "live.db");
            _backupPath = Path.Combine(_directory, "backup.db");
        }

        [Fact]
        public async Task RestoreBackupAsync_NonWalHistoricalBackup_MigratesAndRestoresWal()
        {
            await using (var backup = CreateContext(_backupPath))
            {
                await backup.Database.MigrateAsync("20260704233933_CreditCardPaymentNavigationFix");
            }
            await ExecuteAsync(_backupPath,
                "INSERT INTO Transactions (Date, Amount, Type, PaymentType, CategoryId, DebtStatus, Description, CreatedAt, IsDeleted) " +
                "VALUES ('2026-01-01', 100, 2, 1, 5, 0, 'Из резервной копии', '2026-01-01', 0);" +
                "PRAGMA journal_mode=DELETE;");
            (await ScalarAsync<string>(_backupPath, "PRAGMA journal_mode;")).Should().Be("delete");

            var factory = CreateFactory(_livePath);
            await SettingsService.MigrateAsync(factory);
            var service = new SettingsService(factory);

            (await service.RestoreBackupAsync(_backupPath)).Should().BeTrue();

            (await ScalarAsync<string>(_livePath, "PRAGMA journal_mode;")).Should().Be("wal");
            (await ScalarAsync<string>(_livePath, "PRAGMA integrity_check;")).Should().Be("ok");
            (await ScalarAsync<long>(_livePath, "SELECT COUNT(*) FROM pragma_foreign_key_check;")).Should().Be(0);
            (await ScalarAsync<long>(_livePath, "SELECT COUNT(*) FROM Transactions WHERE Description = 'Из резервной копии';")).Should().Be(1);

            await using (var restarted = CreateContext(_livePath))
            {
                (await restarted.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
                await restarted.Database.MigrateAsync();
            }
            (await ScalarAsync<string>(_livePath, "PRAGMA journal_mode;")).Should().Be("wal");
        }

        private static TestDbContextFactory CreateFactory(string path) => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 5 }.ToString())
            .AddInterceptors(new SqlitePragmaInterceptor())
            .Options);

        private static AppDbContext CreateContext(string path) => CreateFactory(path).CreateDbContext();

        private static async Task ExecuteAsync(string path, string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={path};Pooling=false");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        private static async Task<T> ScalarAsync<T>(string path, string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={path};Pooling=false");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }
}

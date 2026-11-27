using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services.Receipts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace AutoKassa.Services
{
    /// <summary>
    /// Сервис для работы со справочником контрагентов
    /// </summary>
    public class CounterpartyService : ICounterpartyService
    {
        private static readonly ILogger _log = Log.ForContext<CounterpartyService>();
        private static readonly SemaphoreSlim _writeLock = new(1, 1);

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly ReferenceDataCache _cache;
        private readonly IDebtReceiptService _receiptService;

        public CounterpartyService(IDbContextFactory<AppDbContext> contextFactory, ReferenceDataCache cache,
            IDebtReceiptService receiptService)
        {
            _contextFactory = contextFactory;
            _cache = cache;
            _receiptService = receiptService;
        }

        /// <summary>
        /// Получить всех контрагентов
        /// </summary>
        public async Task<IReadOnlyList<Counterparty>> GetAllAsync(CancellationToken ct = default)
        {
            var counterparties = await _cache.GetCounterpartiesAsync().ConfigureAwait(false);
            return counterparties
                .OrderBy(c => c.Type)
                .ThenBy(c => c.Name, SqliteNoCaseComparer.Instance)
                .ToList();
        }

        /// <summary>
        /// Получить активных контрагентов с возможностью фильтрации по типу
        /// </summary>
        public async Task<IReadOnlyList<Counterparty>> GetActiveAsync(CounterpartyType? type = null, CancellationToken ct = default)
        {
            var counterparties = await _cache.GetCounterpartiesAsync().ConfigureAwait(false);
            return counterparties
                .Where(c => c.IsActive && (!type.HasValue || c.Type == type.Value))
                .OrderBy(c => c.Name, SqliteNoCaseComparer.Instance)
                .ToList();
        }

        /// <summary>
        /// Компаратер, повторяющий SQLite COLLATE NOCASE: регистр сворачивается только
        /// для ASCII A-Z, остальные символы (в т.ч. кириллица) сравниваются ordinal.
        /// </summary>
        private sealed class SqliteNoCaseComparer : IComparer<string>
        {
            public static readonly SqliteNoCaseComparer Instance = new();

            public int Compare(string x, string y)
            {
                if (ReferenceEquals(x, y)) return 0;
                if (x is null) return -1;
                if (y is null) return 1;

                var length = Math.Min(x.Length, y.Length);
                for (var i = 0; i < length; i++)
                {
                    var cx = FoldAscii(x[i]);
                    var cy = FoldAscii(y[i]);
                    if (cx != cy)
                        return cx < cy ? -1 : 1;
                }
                return x.Length.CompareTo(y.Length);
            }

            private static char FoldAscii(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
        }

        /// <summary>
        /// Получить контрагента по ID
        /// </summary>
        public async Task<Counterparty?> GetByIdAsync(int id, CancellationToken ct = default)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            return await context.Counterparties.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Добавить нового контрагента
        /// </summary>
        public async Task<Counterparty> AddAsync(Counterparty counterparty, CancellationToken ct = default)
        {
            if (counterparty == null)
                throw new ArgumentNullException(nameof(counterparty));
            var name = NormalizeAndValidate(counterparty);

            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await using var transaction = await BeginWriteTransactionAsync(context, ct).ConfigureAwait(false);
                if (await ExistsAsync(context, name, null, ct).ConfigureAwait(false))
                    throw DuplicateName(name);

                counterparty.Name = name;
                counterparty.CreatedAt = DateTime.Now;
                counterparty.IsActive = true;
                counterparty.Version = 0;
                context.Counterparties.Add(counterparty);
                await SaveChangesAsync(context, name, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                _cache.InvalidateCounterparties();

                _log.Information("Добавлен контрагент ID={Id}, название={Name}, тип={Type}", counterparty.Id, counterparty.Name, counterparty.Type);
                return counterparty;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Обновить контрагента
        /// </summary>
        public async Task UpdateAsync(Counterparty counterparty, CancellationToken ct = default)
        {
            if (counterparty == null)
                throw new ArgumentNullException(nameof(counterparty));
            var name = NormalizeAndValidate(counterparty);

            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await using var transaction = await BeginWriteTransactionAsync(context, ct).ConfigureAwait(false);
                var existing = await context.Counterparties.FindAsync(new object[] { counterparty.Id }, ct).ConfigureAwait(false);
                if (existing == null)
                    throw new InvalidOperationException($"Контрагент ID={counterparty.Id} не найден");
                if (existing.Version != counterparty.Version)
                    throw new InvalidOperationException("Контрагент был изменён в другом открытом редакторе. Закройте форму и откройте её заново.");
                if (await ExistsAsync(context, name, counterparty.Id, ct).ConfigureAwait(false))
                    throw DuplicateName(name);

                existing.Name = name;
                existing.Type = counterparty.Type;
                existing.Phone = counterparty.Phone;
                existing.Notes = counterparty.Notes;
                existing.IsOrganization = counterparty.IsOrganization;
                existing.FullName = counterparty.FullName;
                existing.Address = counterparty.Address;
                existing.Inn = counterparty.Inn;
                existing.Ogrn = counterparty.Ogrn;
                existing.PassportSeriesNumber = counterparty.PassportSeriesNumber;
                existing.PassportIssuedBy = counterparty.PassportIssuedBy;
                existing.PassportIssueDate = counterparty.PassportIssueDate;
                existing.PassportDivisionCode = counterparty.PassportDivisionCode;
                existing.Representative = counterparty.Representative;
                existing.AuthorityBasis = counterparty.AuthorityBasis;
                existing.IsActive = counterparty.IsActive;
                existing.Version++;
                await SaveChangesAsync(context, name, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                counterparty.Version = existing.Version;
                _cache.InvalidateCounterparties();
                await _receiptService.RefreshPartyDetailsAsync(counterparty.Id, ct).ConfigureAwait(false);

                _log.Information("Обновлён контрагент ID={Id}, название={Name}", counterparty.Id, counterparty.Name);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Удалить контрагента. Удаление запрещено, если есть связанные операции (включая удалённые).
        /// </summary>
        public async Task DeleteAsync(int id, CancellationToken ct = default)
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var counterparty = await context.Counterparties.FindAsync(new object[] { id }, ct).ConfigureAwait(false);
                if (counterparty == null)
                    throw new InvalidOperationException($"Контрагент ID={id} не найден");

                var hasTransactions = await context.Transactions.AnyAsync(t => t.CounterpartyId == id, ct).ConfigureAwait(false);
                if (hasTransactions)
                    throw new InvalidOperationException("Нельзя удалить контрагента, у которого есть связанные операции");

                context.Counterparties.Remove(counterparty);
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                _cache.InvalidateCounterparties();
                _log.Information("Удалён контрагент ID={Id}", id);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Проверить существование контрагента с указанным именем (регистронезависимо)
        /// </summary>
        public async Task<bool> ExistsAsync(string name, int? excludeId = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            return await ExistsAsync(context, name.Trim(), excludeId, ct).ConfigureAwait(false);
        }

        private static string NormalizeAndValidate(Counterparty counterparty)
        {
            var name = counterparty.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Название контрагента не может быть пустым", nameof(counterparty));
            if (name.Length > 150)
                throw new ArgumentException("Название контрагента не должно превышать 150 символов", nameof(counterparty));
            if (counterparty.Phone?.Length > 20)
                throw new ArgumentException("Телефон не должен превышать 20 символов", nameof(counterparty));
            if (counterparty.Notes?.Length > 500)
                throw new ArgumentException("Заметки не должны превышать 500 символов", nameof(counterparty));
            return name;
        }

        private static async Task<bool> ExistsAsync(AppDbContext context, string name, int? excludeId, CancellationToken ct)
        {
            var counterparties = await context.Counterparties
                .AsNoTracking()
                .Select(c => new { c.Id, c.Name })
                .ToListAsync(ct)
                .ConfigureAwait(false);
            return counterparties.Any(c => string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                                           (!excludeId.HasValue || c.Id != excludeId.Value));
        }

        private static InvalidOperationException DuplicateName(string name) =>
            new($"Контрагент с названием «{name}» уже существует");

        private static async Task<SqliteTransaction> BeginWriteTransactionAsync(AppDbContext context, CancellationToken ct)
        {
            await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
            var transaction = ((SqliteConnection)context.Database.GetDbConnection()).BeginTransaction(deferred: false);
            await context.Database.UseTransactionAsync(transaction, ct).ConfigureAwait(false);
            return transaction;
        }

        private static async Task SaveChangesAsync(AppDbContext context, string name, CancellationToken ct)
        {
            try
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
            {
                throw DuplicateName(name);
            }
        }
    }
}

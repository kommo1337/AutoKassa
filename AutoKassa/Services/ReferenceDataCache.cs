using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoKassa.Models;
using Microsoft.EntityFrameworkCore;

namespace AutoKassa.Services
{
    /// <summary>
    /// Singleton-кэш справочников (категории, контрагенты, кредитные карты).
    /// Исключает повторные запросы к БД при каждом открытии редактора операции
    /// и при одновременной загрузке нескольких ViewModel.
    ///
    /// Инвалидация: сервисы справочников сбрасывают свою секцию после мутаций
    /// (Add/Update/Delete/Reorder), полный сброс — по <see cref="IDataChangeService.DataChanged"/>
    /// (охватывает восстановление бэкапа и прочие внешние изменения).
    ///
    /// Наружу отдаются клоны: мутация полученных объектов в ViewModel
    /// (например, CategoryItemViewModel.Model при переименовании) не портит кэш.
    /// </summary>
    public class ReferenceDataCache
    {
        private sealed class CacheEntry<T>
        {
            public readonly object Sync = new();
            public List<T> Items;
            public int Generation;
        }

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private readonly CacheEntry<Category> _categories = new();
        private readonly CacheEntry<Counterparty> _counterparties = new();
        private readonly CacheEntry<CreditCard> _creditCards = new();

        public ReferenceDataCache(
            IDbContextFactory<AppDbContext> contextFactory,
            IDataChangeService dataChangeService)
        {
            _contextFactory = contextFactory;
            // Singleton, отписка не нужна: живёт столько же, сколько IDataChangeService
            dataChangeService.DataChanged += InvalidateAll;
        }

        /// <summary>
        /// Полный сброс кэша (по событию DataChanged)
        /// </summary>
        public void InvalidateAll()
        {
            InvalidateCategories();
            InvalidateCounterparties();
            InvalidateCreditCards();
        }

        public void InvalidateCategories() => Invalidate(_categories);
        public void InvalidateCounterparties() => Invalidate(_counterparties);
        public void InvalidateCreditCards() => Invalidate(_creditCards);

        /// <summary>
        /// Все категории без сортировки (клоны); порядок задаёт вызывающий сервис
        /// </summary>
        public Task<List<Category>> GetCategoriesAsync() => GetAsync(
            _categories,
            context => context.Categories.AsNoTracking().ToListAsync(),
            Clone);

        /// <summary>
        /// Все контрагенты без сортировки (клоны); порядок задаёт вызывающий сервис
        /// </summary>
        public Task<List<Counterparty>> GetCounterpartiesAsync() => GetAsync(
            _counterparties,
            context => context.Counterparties.AsNoTracking().ToListAsync(),
            Clone);

        /// <summary>
        /// Все кредитные карты без сортировки (клоны); порядок задаёт вызывающий сервис
        /// </summary>
        public Task<List<CreditCard>> GetCreditCardsAsync() => GetAsync(
            _creditCards,
            context => context.CreditCards.AsNoTracking().ToListAsync(),
            Clone);

        private static void Invalidate<T>(CacheEntry<T> entry)
        {
            lock (entry.Sync)
            {
                entry.Generation++;
                entry.Items = null;
            }
        }

        private async Task<List<T>> GetAsync<T>(
            CacheEntry<T> entry,
            Func<AppDbContext, Task<List<T>>> load,
            Func<T, T> clone)
        {
            lock (entry.Sync)
            {
                if (entry.Items != null)
                    return entry.Items.Select(clone).ToList();
            }

            await _loadLock.WaitAsync().ConfigureAwait(false);
            try
            {
                int generation;
                lock (entry.Sync)
                {
                    if (entry.Items != null)
                        return entry.Items.Select(clone).ToList();
                    generation = entry.Generation;
                }

                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var loaded = await load(context).ConfigureAwait(false);

                lock (entry.Sync)
                {
                    if (entry.Generation == generation)
                        entry.Items = loaded;
                }

                return loaded.Select(clone).ToList();
            }
            finally
            {
                _loadLock.Release();
            }
        }

        private static Category Clone(Category c) => new()
        {
            Id = c.Id,
            Name = c.Name,
            Type = c.Type,
            IsActive = c.IsActive,
            IsSystem = c.IsSystem,
            Color = c.Color,
            SortOrder = c.SortOrder,
            CreatedAt = c.CreatedAt
        };

        private static Counterparty Clone(Counterparty c) => new()
        {
            Id = c.Id,
            Name = c.Name,
            Version = c.Version,
            Type = c.Type,
            Phone = c.Phone,
            Notes = c.Notes,
            IsActive = c.IsActive,
            CreatedAt = c.CreatedAt
        };

        private static CreditCard Clone(CreditCard c) => new()
        {
            Id = c.Id,
            Name = c.Name,
            BankName = c.BankName,
            Limit = c.Limit,
            InterestRate = c.InterestRate,
            StatementDay = c.StatementDay,
            PaymentDay = c.PaymentDay,
            LastPaymentDate = c.LastPaymentDate,
            MinimumPaymentPercent = c.MinimumPaymentPercent,
            InitialDebt = c.InitialDebt,
            IsActive = c.IsActive,
            CreatedAt = c.CreatedAt
        };
    }
}

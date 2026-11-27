using System.Text.RegularExpressions;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace AutoKassa.Services
{
    /// <summary>
    /// Сервис для работы с категориями
    /// </summary>
    public class CategoryService : ICategoryService
    {
        private static readonly ILogger _log = Log.ForContext<CategoryService>();
        private static readonly SemaphoreSlim _writeLock = new(1, 1);
        private static readonly Regex ColorPattern = new("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly ReferenceDataCache _cache;

        public CategoryService(IDbContextFactory<AppDbContext> contextFactory, ReferenceDataCache cache)
        {
            _contextFactory = contextFactory;
            _cache = cache;
        }

        /// <summary>
        /// Получить все категории
        /// </summary>
        public async Task<List<Category>> GetAllAsync()
        {
            var categories = await _cache.GetCategoriesAsync().ConfigureAwait(false);
            return categories
                .OrderBy(c => c.Type)
                .ThenBy(c => c.SortOrder)
                .ThenBy(c => c.Name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Получить количество категорий (SQL COUNT, без загрузки записей)
        /// </summary>
        public async Task<int> GetCountAsync()
        {
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await context.Categories.CountAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Получить активные категории
        /// </summary>
        public async Task<List<Category>> GetActiveAsync()
        {
            var categories = await _cache.GetCategoriesAsync().ConfigureAwait(false);
            return categories
                .Where(c => c.IsActive)
                .OrderBy(c => c.Type)
                .ThenBy(c => c.SortOrder)
                .ThenBy(c => c.Name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Получить категории по типу
        /// </summary>
        public async Task<List<Category>> GetByTypeAsync(OperationType type, bool activeOnly = true)
        {
            var categories = await _cache.GetCategoriesAsync().ConfigureAwait(false);
            return categories
                .Where(c => c.Type == type && (!activeOnly || c.IsActive))
                .OrderBy(c => c.SortOrder)
                .ThenBy(c => c.Name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Получить категорию по ID
        /// </summary>
        public async Task<Category> GetByIdAsync(int id)
        {
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await context.Categories.FindAsync(id).ConfigureAwait(false);
        }

        /// <summary>
        /// Добавить новую категорию
        /// </summary>
        public async Task<Category> AddAsync(Category category)
        {
            if (category == null)
                throw new ArgumentNullException(nameof(category));

            var name = NormalizeAndValidate(category.Name, category.Color);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                await using var transaction = await BeginWriteTransactionAsync(context).ConfigureAwait(false);
                if (await ExistsAsync(context, name, category.Type).ConfigureAwait(false))
                    throw DuplicateName(name);

                category.Name = name;
                category.CreatedAt = DateTime.Now;
                category.IsActive = true;
                category.IsSystem = false;
                context.Categories.Add(category);
                await SaveChangesAsync(context, name).ConfigureAwait(false);
                await transaction.CommitAsync().ConfigureAwait(false);
                _cache.InvalidateCategories();

                _log.Information("Добавлена категория ID={Id}, название={Name}, тип={Type}", category.Id, category.Name, category.Type);
                return category;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Обновить категорию
        /// </summary>
        public async Task UpdateAsync(Category category)
        {
            if (category == null)
                throw new ArgumentNullException(nameof(category));

            var name = NormalizeAndValidate(category.Name, category.Color);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                await using var transaction = await BeginWriteTransactionAsync(context).ConfigureAwait(false);
                var existing = await context.Categories.FindAsync(category.Id).ConfigureAwait(false);
                if (existing == null)
                    throw new InvalidOperationException($"Категория ID={category.Id} не найдена");

                if (existing.IsSystem && !string.Equals(existing.Name, name, StringComparison.Ordinal))
                    throw new InvalidOperationException("Нельзя переименовать системную категорию");
                if (existing.Type != category.Type)
                    throw new InvalidOperationException("Нельзя изменить тип существующей категории");
                if (existing.IsSystem != category.IsSystem)
                    throw new InvalidOperationException("Нельзя изменить системный признак категории");
                if (await ExistsAsync(context, name, existing.Type, category.Id).ConfigureAwait(false))
                    throw DuplicateName(name);
                if (!category.IsActive)
                    await EnsureNotDefaultAsync(context, category.Id, "деактивировать").ConfigureAwait(false);

                existing.Name = name;
                existing.Color = category.Color;
                existing.SortOrder = category.SortOrder;
                existing.IsActive = category.IsActive;
                await SaveChangesAsync(context, name).ConfigureAwait(false);
                await transaction.CommitAsync().ConfigureAwait(false);
                _cache.InvalidateCategories();

                _log.Information("Обновлена категория ID={Id}, название={Name}", category.Id, category.Name);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Удалить категорию
        /// </summary>
        public async Task<bool> DeleteAsync(int id)
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var category = await context.Categories.FindAsync(id).ConfigureAwait(false);
                if (category == null) return false;
                if (category.IsSystem)
                    throw new InvalidOperationException("Нельзя удалить системную категорию");

                await EnsureNotDefaultAsync(context, id, "удалить").ConfigureAwait(false);
                var hasTransactions = await context.Transactions.AnyAsync(t => t.CategoryId == id).ConfigureAwait(false);
                if (hasTransactions)
                {
                    _log.Warning("Попытка удалить категорию ID={Id} с привязанными операциями — отклонено", id);
                    return false;
                }

                context.Categories.Remove(category);
                await context.SaveChangesAsync().ConfigureAwait(false);
                _cache.InvalidateCategories();
                _log.Information("Удалена категория ID={Id}", id);
                return true;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Деактивировать категорию
        /// </summary>
        public async Task DeactivateAsync(int id)
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var category = await context.Categories.FindAsync(id).ConfigureAwait(false);
                if (category == null) return;

                await EnsureNotDefaultAsync(context, id, "деактивировать").ConfigureAwait(false);
                category.IsActive = false;
                await context.SaveChangesAsync().ConfigureAwait(false);
                _cache.InvalidateCategories();
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Получить количество всех связанных операций по категории, включая удалённые
        /// </summary>
        public async Task<int> GetOperationCountAsync(int categoryId)
        {
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await context.Transactions.Where(t => t.CategoryId == categoryId).CountAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Проверить существование категории с таким именем и типом
        /// </summary>
        public async Task<bool> ExistsAsync(string name, OperationType type, int? excludeId = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await ExistsAsync(context, name.Trim(), type, excludeId).ConfigureAwait(false);
        }

        public async Task ReorderAsync(List<(int Id, int SortOrder)> updates)
        {
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            var ids = updates.Select(u => u.Id).ToList();
            var categories = await context.Categories.Where(c => ids.Contains(c.Id)).ToListAsync().ConfigureAwait(false);
            var categoryDict = categories.ToDictionary(c => c.Id);
            foreach (var (id, sortOrder) in updates)
            {
                if (categoryDict.TryGetValue(id, out var category))
                    category.SortOrder = sortOrder;
            }
            await context.SaveChangesAsync().ConfigureAwait(false);
            _cache.InvalidateCategories();
        }

        private static string NormalizeAndValidate(string name, string color)
        {
            var normalized = name?.Trim();
            if (string.IsNullOrWhiteSpace(normalized))
                throw new ArgumentException("Название категории не может быть пустым", nameof(name));
            if (normalized.Length > 100)
                throw new ArgumentException("Название категории не должно превышать 100 символов", nameof(name));
            if (color == null || !ColorPattern.IsMatch(color))
                throw new ArgumentException("Цвет категории должен быть задан в формате #RRGGBB", nameof(color));
            return normalized;
        }

        private static async Task<bool> ExistsAsync(AppDbContext context, string name, OperationType type, int? excludeId = null)
        {
            var names = await context.Categories
                .AsNoTracking()
                .Where(c => c.Type == type)
                .Select(c => new { c.Id, c.Name })
                .ToListAsync()
                .ConfigureAwait(false);
            return names.Any(c => string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                                  (!excludeId.HasValue || c.Id != excludeId.Value));
        }

        private static async Task EnsureNotDefaultAsync(AppDbContext context, int id, string action)
        {
            var settings = await context.AppSettings.FirstOrDefaultAsync().ConfigureAwait(false);
            if (settings?.DefaultIncomeCategoryId == id || settings?.DefaultExpenseCategoryId == id)
            {
                _log.Warning("Попытка изменить дефолтную категорию ID={Id} — отклонено", id);
                throw new InvalidOperationException($"Нельзя {action} категорию, установленную по умолчанию. Сначала измените категорию по умолчанию в настройках.");
            }
        }

        private static InvalidOperationException DuplicateName(string name) =>
            new($"Категория с названием «{name}» уже существует");

        private static async Task<SqliteTransaction> BeginWriteTransactionAsync(AppDbContext context, CancellationToken ct = default)
        {
            await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
            var transaction = ((SqliteConnection)context.Database.GetDbConnection()).BeginTransaction(deferred: false);
            await context.Database.UseTransactionAsync(transaction, ct).ConfigureAwait(false);
            return transaction;
        }

        private static async Task SaveChangesAsync(AppDbContext context, string name)
        {
            try
            {
                await context.SaveChangesAsync().ConfigureAwait(false);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
            {
                throw DuplicateName(name);
            }
        }
    }
}

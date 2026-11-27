using AutoKassa.Models;
using AutoKassa.Models.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace AutoKassa.Services
{
    /// <summary>
    /// Сервис для работы с настройками приложения
    /// </summary>
    public class SettingsService : ISettingsService
    {
        private static readonly ILogger _log = Log.ForContext<SettingsService>();

        // Явные опции JSON: MaxDepth=32 достаточно для плоской структуры настроек и защищает
        // от чрезмерно вложенного JSON при импорте (неявный дефолт System.Text.Json — 64).
        private static readonly JsonSerializerOptions JsonOptions = new() { MaxDepth = 32, PropertyNameCaseInsensitive = false };

        // Отдельные опции для экспорта: файл настроек записывается с отступами для читаемости.
        private static readonly JsonSerializerOptions JsonExportOptions = new() { MaxDepth = 32, PropertyNameCaseInsensitive = false, WriteIndented = true };

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private AppSettings _cachedSettings;
        private readonly SemaphoreSlim _settingsLock = new(1, 1);

        public SettingsService(IDbContextFactory<AppDbContext> contextFactory)
        {
            _contextFactory = contextFactory;
            // НЕ загружаем настройки в конструкторе — это блокирует поток инициализации DI.
            // Ленивая загрузка происходит при первом обращении через GetSettings().
        }

        /// <summary>
        /// Применить все pending миграции. Вызывать из App.OnStartup() ДО создания остальных сервисов.
        /// </summary>
        public static async Task MigrateAsync(IDbContextFactory<AppDbContext> contextFactory, CancellationToken ct = default)
        {
            await using var context = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await context.Database.MigrateAsync(ct).ConfigureAwait(false);

            // Включаем WAL-режим SQLite для лучшей конкурентности читателей и писателей.
            // WAL позволяет читать из БД во время записи, что критично для стабильности на слабом железе.
            // journal_mode — персистентная настройка файла БД, достаточно выставить один раз.
            // Остальные PRAGMA (synchronous/temp_store/cache_size) живут в рамках соединения
            // и применяются SqlitePragmaInterceptor при каждом открытии соединения.
            await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Загрузить настройки из БД (с кешированием)
        /// </summary>
        private void LoadSettings()
        {
            using var context = _contextFactory.CreateDbContext();
            _cachedSettings = context.AppSettings.FirstOrDefault(s => s.Id == 1);

            // Если настроек нет (не должно быть, т.к. есть seed data), создаем
            if (_cachedSettings == null)
            {
                _cachedSettings = CreateDefaultSettings();
            }
        }

        /// <summary>
        /// Получить настройки приложения (ленивая загрузка при первом вызове)
        /// </summary>
        public AppSettings GetSettings()
        {
            _settingsLock.Wait();
            try
            {
                if (_cachedSettings == null)
                {
                    LoadSettings();
                }
                return _cachedSettings;
            }
            finally
            {
                _settingsLock.Release();
            }
        }

        /// <summary>
        /// Проверить, установлен ли пароль
        /// </summary>
        public bool IsPasswordSet()
        {
            return !string.IsNullOrEmpty(GetSettings().PasswordHash);
        }

        /// <summary>
        /// Получить таймаут автоблокировки (в минутах)
        /// </summary>
        public int GetAutoLockTimeout()
        {
            return GetSettings().AutoLockTimeout;
        }

        /// <summary>
        /// Получить текущую тему
        /// </summary>
        public string GetTheme()
        {
            return GetSettings().Theme;
        }

        /// <summary>
        /// Получить тип операции по умолчанию
        /// </summary>
        public OperationType GetDefaultOperationType()
        {
            return (OperationType)GetSettings().DefaultOperationType;
        }

        /// <summary>
        /// Получить ID категории по умолчанию для типа операции (async)
        /// </summary>
        public async Task<int?> GetDefaultCategoryIdAsync(OperationType type)
        {
            var settings = await GetSettingsAsync().ConfigureAwait(false);
            return type == OperationType.Income
                ? settings.DefaultIncomeCategoryId
                : settings.DefaultExpenseCategoryId;
        }

        /// <summary>
        /// Установить пароль (async)
        /// </summary>
        public Task SetPasswordAsync(string passwordHash, SecurityQuestion? questionId, string answerHash, string customQuestion = null) =>
            UpdateSettingsAsync(settings =>
            {
                settings.PasswordHash = passwordHash;
                settings.SecurityQuestionId = questionId;
                settings.SecurityAnswerHash = answerHash;
                settings.CustomSecurityQuestion = customQuestion;
            });

        /// <summary>
        /// Обновить пароль (async)
        /// </summary>
        public Task UpdatePasswordAsync(string newPasswordHash) =>
            UpdateSettingsAsync(settings => settings.PasswordHash = newPasswordHash);

        /// <summary>
        /// Установить таймаут автоблокировки (async)
        /// </summary>
        public Task SetAutoLockTimeoutAsync(int minutes) =>
            UpdateSettingsAsync(settings => settings.AutoLockTimeout = minutes);

        /// <summary>
        /// Установить тему (async)
        /// </summary>
        public Task SetThemeAsync(string theme) =>
            UpdateSettingsAsync(settings => settings.Theme = theme);

        /// <summary>
        /// Установить тип операции по умолчанию (async)
        /// </summary>
        public Task SetDefaultOperationTypeAsync(OperationType type) =>
            UpdateSettingsAsync(settings => settings.DefaultOperationType = (int)type);

        /// <summary>
        /// Установить категорию по умолчанию для типа операции (async)
        /// </summary>
        public Task SetDefaultCategoryIdAsync(OperationType type, int? categoryId) =>
            UpdateSettingsAsync(settings =>
            {
                if (type == OperationType.Income)
                    settings.DefaultIncomeCategoryId = categoryId;
                else
                    settings.DefaultExpenseCategoryId = categoryId;
            });

        #region Асинхронные методы

        /// <summary>
        /// Получить настройки асинхронно
        /// </summary>
        public async Task<AppSettings> GetSettingsAsync()
        {
            await _settingsLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cachedSettings == null)
                {
                    await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                    _cachedSettings = await context.AppSettings.FirstOrDefaultAsync(s => s.Id == 1).ConfigureAwait(false) ?? CreateDefaultSettings();
                }
                return _cachedSettings;
            }
            finally
            {
                _settingsLock.Release();
            }
        }

        /// <summary>
        /// Сохранить настройки асинхронно
        /// </summary>
        public async Task SaveSettingsAsync(AppSettings settings)
        {
            await _settingsLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await SaveSettingsLockedAsync(settings).ConfigureAwait(false);
            }
            finally
            {
                _settingsLock.Release();
            }
        }

        private async Task UpdateSettingsAsync(Action<AppSettings> update, CancellationToken ct = default)
        {
            await _settingsLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var settings = await context.AppSettings.SingleAsync(s => s.Id == 1, ct).ConfigureAwait(false);
                update(settings);
                await SaveSettingsLockedAsync(settings, context, ct).ConfigureAwait(false);
            }
            finally
            {
                _settingsLock.Release();
            }
        }

        private async Task SaveSettingsLockedAsync(AppSettings settings, AppDbContext? context = null, CancellationToken ct = default)
        {
            if (settings.Id != 1)
                throw new ArgumentException("Настройки должны иметь Id = 1", nameof(settings));

            if (Math.Abs(settings.InitialBalance) > FinancialLimits.MaxAmount
                || settings.CreditCardLimit > FinancialLimits.MaxAmount
                || settings.CreditCardCurrentDebt > FinancialLimits.MaxAmount)
                throw new ArgumentException($"Денежные значения настроек не должны превышать {FinancialLimits.MaxAmount} по модулю", nameof(settings));

            if (settings.BackupPath != null && SanitizeBackupPath(settings.BackupPath) == null)
                throw new ArgumentException("Путь резервного копирования должен находиться в профиле пользователя или каталоге приложения", nameof(settings));

            if (context == null)
            {
                await using var ownedContext = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await SaveSettingsLockedAsync(settings, ownedContext, ct).ConfigureAwait(false);
                return;
            }

            var storedVersion = await context.AppSettings
                .AsNoTracking()
                .Where(s => s.Id == 1)
                .Select(s => s.Version)
                .SingleAsync(ct)
                .ConfigureAwait(false);
            if (settings.Version != storedVersion)
                throw new DbUpdateConcurrencyException("Настройки были изменены другой операцией. Повторите сохранение после обновления данных.");

            settings.Version = storedVersion + 1;
            try
            {
                context.Update(settings);
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                _cachedSettings = CloneSettings(settings);
            }
            catch
            {
                settings.Version = storedVersion;
                throw;
            }
        }

        /// <summary>
        /// Сбросить настройки к значениям по умолчанию
        /// </summary>
        public async Task ResetToDefaultsAsync()
        {
            await _settingsLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cachedSettings == null)
                    LoadSettings();

                var currentPassword = _cachedSettings!.PasswordHash;
                var currentSecurityQuestion = _cachedSettings.SecurityQuestionId;
                var currentSecurityAnswer = _cachedSettings.SecurityAnswerHash;
                var currentCustomQuestion = _cachedSettings.CustomSecurityQuestion;
                var settings = CloneSettings(_cachedSettings);

                // Создаем настройки по умолчанию, сохраняя пароль
                settings.AutoLockTimeout = 10;
                settings.AutoLockEnabled = true;
                settings.Theme = "Light";
                settings.DefaultPeriodFilter = "Month";
                settings.ShowNotifications = true;
                settings.ShowOperationsInSidebar = false;
                settings.DefaultPageSize = 20;
                settings.ConfirmDelete = true;
                settings.AutoGenerateReports = false;
                settings.BackupEnabled = false;
                settings.AutoBackupDays = 7;
                settings.BackupFrequency = "Weekly";
                settings.BackupKeepCount = 10;
                settings.BackupPath = null;
                settings.YandexDiskBackupEnabled = false;
                settings.YandexDiskLastBackupUtc = null;
                settings.RequirePasswordOnStartup = true;
                settings.PasswordExpireDays = 0;
                settings.Language = "ru-RU";
                settings.WindowWidth = 1200;
                settings.WindowHeight = 700;
                settings.DefaultOperationType = (int)OperationType.Expense;
                settings.DefaultIncomeCategoryId = null;
                settings.DefaultExpenseCategoryId = null;
                settings.InitialBalance = 0m;
                settings.DefaultPaymentType = 1;
                settings.CreditCardLimit = 0m;
                settings.CreditCardCurrentDebt = 0m;
                settings.CreditCardInterestRate = 0m;
                settings.CreditCardPaymentDay = 10;
                settings.CreditCardLastPaymentDate = null;
                settings.CreditCardMinimumPaymentPercent = 5m;

                // Восстанавливаем пароль
                settings.PasswordHash = currentPassword;
                settings.SecurityQuestionId = currentSecurityQuestion;
                settings.SecurityAnswerHash = currentSecurityAnswer;
                settings.CustomSecurityQuestion = currentCustomQuestion;

                await SaveSettingsLockedAsync(settings).ConfigureAwait(false);
            }
            finally
            {
                _settingsLock.Release();
            }
        }

        /// <summary>
        /// Экспортировать настройки в JSON файл
        /// </summary>
        public async Task<bool> ExportSettingsAsync(string filePath)
        {
            try
            {
                var settings = GetSettings();
                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var exportData = new SettingsExportData
                {
                    SchemaVersion = 1,
                    AutoLockTimeout = settings.AutoLockTimeout,
                    AutoLockEnabled = settings.AutoLockEnabled,
                    DefaultPeriodFilter = settings.DefaultPeriodFilter,
                    DefaultPageSize = settings.DefaultPageSize,
                    AutoGenerateReports = settings.AutoGenerateReports,
                    BackupEnabled = settings.BackupEnabled,
                    AutoBackupDays = settings.AutoBackupDays,
                    BackupKeepCount = settings.BackupKeepCount,
                    BackupPath = settings.BackupPath,
                    YandexDiskBackupEnabled = settings.YandexDiskBackupEnabled,
                    RequirePasswordOnStartup = settings.RequirePasswordOnStartup,
                    DefaultOperationType = settings.DefaultOperationType,
                    DefaultPaymentType = settings.DefaultPaymentType,
                    InitialBalance = settings.InitialBalance,
                    DefaultIncomeCategory = await GetCategoryNameAsync(context, settings.DefaultIncomeCategoryId).ConfigureAwait(false),
                    DefaultExpenseCategory = await GetCategoryNameAsync(context, settings.DefaultExpenseCategoryId).ConfigureAwait(false),
                    ExportDate = DateTime.Now
                };

                var json = JsonSerializer.Serialize(exportData, JsonExportOptions);
                await File.WriteAllTextAsync(filePath, json).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Ошибка экспорта настроек в {FilePath}", filePath);
                return false;
            }
        }

        /// <summary>
        /// Импортировать настройки из JSON файла
        /// </summary>
        public async Task<bool> ImportSettingsAsync(string filePath)
        {
            try
            {
                var json = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
                var importData = JsonSerializer.Deserialize<SettingsExportData>(json, JsonOptions);
                if (importData == null || importData.SchemaVersion > 1)
                    return false;

                var settings = CloneSettings(GetSettings());
                if (importData.AutoLockTimeout is int autoLockTimeout)
                    settings.AutoLockTimeout = NormalizeImportedValue(nameof(AppSettings.AutoLockTimeout), autoLockTimeout, 1, 60, 10);
                if (importData.AutoLockEnabled is bool autoLockEnabled)
                    settings.AutoLockEnabled = autoLockEnabled;
                if (importData.DefaultPeriodFilter != null)
                    settings.DefaultPeriodFilter = NormalizeImportedString(nameof(AppSettings.DefaultPeriodFilter), importData.DefaultPeriodFilter, "Month", "Today", "Week", "Month", "Quarter", "Year");
                if (importData.DefaultPageSize is int pageSize)
                    settings.DefaultPageSize = NormalizeImportedValue(nameof(AppSettings.DefaultPageSize), pageSize, 10, 100, 20);
                if (importData.AutoGenerateReports is bool autoGenerateReports)
                    settings.AutoGenerateReports = autoGenerateReports;
                if (importData.BackupEnabled is bool backupEnabled)
                    settings.BackupEnabled = backupEnabled;
                if (importData.AutoBackupDays is int autoBackupDays)
                    settings.AutoBackupDays = NormalizeImportedValue(nameof(AppSettings.AutoBackupDays), autoBackupDays, 1, 365, 7);
                if (importData.BackupKeepCount is int backupKeepCount)
                    settings.BackupKeepCount = NormalizeImportedValue(nameof(AppSettings.BackupKeepCount), backupKeepCount, 1, 100, 10);
                if (importData.BackupPath != null)
                {
                    settings.BackupPath = string.IsNullOrWhiteSpace(importData.BackupPath) ? null : SanitizeBackupPath(importData.BackupPath);
                    if (importData.BackupPath.Trim().Length > 0 && settings.BackupPath == null)
                        return false;
                }
                if (importData.YandexDiskBackupEnabled is bool yandexEnabled)
                    settings.YandexDiskBackupEnabled = yandexEnabled;
                if (importData.RequirePasswordOnStartup is bool requirePassword)
                    settings.RequirePasswordOnStartup = requirePassword;
                if (importData.DefaultOperationType is int operationType)
                    settings.DefaultOperationType = NormalizeImportedEnum<OperationType>(nameof(AppSettings.DefaultOperationType), operationType, (int)OperationType.Expense);
                if (importData.DefaultPaymentType is int paymentType)
                    settings.DefaultPaymentType = NormalizeImportedValue(nameof(AppSettings.DefaultPaymentType), paymentType, 1, 2, 1);
                if (importData.InitialBalance is decimal initialBalance)
                    settings.InitialBalance = NormalizeImportedValue(nameof(AppSettings.InitialBalance), initialBalance, -FinancialLimits.MaxAmount, FinancialLimits.MaxAmount, 0m);

                await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
                if (importData.DefaultIncomeCategory != null)
                    settings.DefaultIncomeCategoryId = await ResolveCategoryIdAsync(context, importData.DefaultIncomeCategory, OperationType.Income).ConfigureAwait(false);
                if (importData.DefaultExpenseCategory != null)
                    settings.DefaultExpenseCategoryId = await ResolveCategoryIdAsync(context, importData.DefaultExpenseCategory, OperationType.Expense).ConfigureAwait(false);

                await SaveSettingsAsync(settings).ConfigureAwait(false);
                _log.Information("Настройки импортированы из {FilePath}", filePath);
                return true;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Ошибка импорта настроек из {FilePath}", filePath);
                return false;
            }
        }

        private static async Task<string?> GetCategoryNameAsync(AppDbContext context, int? categoryId) =>
            categoryId == null
                ? null
                : await context.Categories.Where(c => c.Id == categoryId).Select(c => c.Name).SingleOrDefaultAsync().ConfigureAwait(false);

        private static async Task<int?> ResolveCategoryIdAsync(AppDbContext context, string name, OperationType type)
        {
            var categoryId = await context.Categories
                .Where(c => c.Name == name && c.Type == type && c.IsActive)
                .Select(c => (int?)c.Id)
                .SingleOrDefaultAsync()
                .ConfigureAwait(false);
            if (categoryId == null)
                _log.Warning("Импорт настроек: категория {CategoryName} типа {CategoryType} не найдена", name, type);
            return categoryId;
        }

        /// <summary>
        /// Нормализовать целочисленное значение из импортируемого файла:
        /// значение вне диапазона заменяется на <paramref name="fallback"/> с предупреждением в лог.
        /// </summary>
        private static int NormalizeImportedValue(string fieldName, int value, int min, int max, int fallback)
        {
            if (value >= min && value <= max)
                return value;

            _log.Warning("Импорт настроек: {Field}={Value} вне диапазона {Min}..{Max}, заменено на {Fallback}",
                fieldName, value, min, max, fallback);
            return fallback;
        }

        /// <summary>
        /// Нормализовать вещественное значение из импортируемого файла (см. перегрузку для int).
        /// </summary>
        private static double NormalizeImportedValue(string fieldName, double value, double min, double max, double fallback)
        {
            if (value >= min && value <= max)
                return value;

            _log.Warning("Импорт настроек: {Field}={Value} вне диапазона {Min}..{Max}, заменено на {Fallback}",
                fieldName, value, min, max, fallback);
            return fallback;
        }

        /// <summary>
        /// Нормализовать decimal-значение из импортируемого файла (см. перегрузку для int).
        /// </summary>
        private static decimal NormalizeImportedValue(string fieldName, decimal value, decimal min, decimal max, decimal fallback)
        {
            if (value >= min && value <= max)
                return value;

            _log.Warning("Импорт настроек: {Field}={Value} вне диапазона {Min}..{Max}, заменено на {Fallback}",
                fieldName, value, min, max, fallback);
            return fallback;
        }

        /// <summary>
        /// Нормализовать неотрицательное decimal-значение из импортируемого файла.
        /// </summary>
        private static decimal NormalizeImportedNonNegative(string fieldName, decimal value)
        {
            if (value >= 0m && value <= FinancialLimits.MaxAmount)
                return value;

            _log.Warning("Импорт настроек: {Field}={Value} вне диапазона 0..{Max}, заменено на 0", fieldName, value, FinancialLimits.MaxAmount);
            return 0m;
        }

        /// <summary>
        /// Нормализовать значение enum из импортируемого файла:
        /// значение, не определённое в <typeparamref name="TEnum"/>, заменяется на <paramref name="fallback"/>.
        /// </summary>
        private static int NormalizeImportedEnum<TEnum>(string fieldName, int value, int fallback) where TEnum : struct, Enum
        {
            if (Enum.IsDefined(typeof(TEnum), value))
                return value;

            _log.Warning("Импорт настроек: {Field}={Value} не является значением {EnumType}, заменено на {Fallback}",
                fieldName, value, typeof(TEnum).Name, fallback);
            return fallback;
        }

        /// <summary>
        /// Нормализовать строковое значение из импортируемого файла:
        /// значение вне списка допустимых заменяется на <paramref name="fallback"/>.
        /// Отсутствующее в файле поле (null) заменяется дефолтом без предупреждения.
        /// </summary>
        private static string NormalizeImportedString(string fieldName, string? value, string fallback, params string[] allowedValues)
        {
            if (value == null)
                return fallback;

            if (allowedValues.Contains(value, StringComparer.OrdinalIgnoreCase))
                return value;

            _log.Warning("Импорт настроек: {Field}={Value} не входит в допустимые ({Allowed}), заменено на {Fallback}",
                fieldName, value, string.Join("/", allowedValues), fallback);
            return fallback;
        }

        /// <summary>
        /// Создать резервную копию базы данных: снимок через <see cref="CreateSqliteSnapshotAsync"/>
        /// плюс локальная ротация сверх лимита. Контракт локального сценария — ошибки в null.
        /// </summary>
        public async Task<string?> CreateBackupAsync(string backupPath, CancellationToken ct = default)
        {
            try
            {
                var backupFilePath = await CreateSqliteSnapshotAsync(backupPath, ct).ConfigureAwait(false);

                // Локальная ротация — ответственность локального бэкапа, а не фабрики снимка:
                // облачная очередь получает снимок без чужих побочных эффектов (раздел 5 аудита).
                CleanupOldBackups(backupPath, GetSettings().BackupKeepCount);
                return backupFilePath;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Error(ex, "Ошибка создания резервной копии в {BackupPath}", backupPath);
                return null;
            }
        }

        /// <inheritdoc />
        /// <summary>
        /// Создать согласованный снимок базы данных через SQLite Online Backup API.
        /// Корректно обрабатывает WAL-режим без закрытия соединений и без SQL-инъекций.
        /// Без локальной ротации; ошибки пробрасываются вызывающему коду.
        /// </summary>
        public async Task<string> CreateSqliteSnapshotAsync(string targetDirectory, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            string dbPath;
            string sourceConnectionString;
            using (var context = _contextFactory.CreateDbContext())
            {
                dbPath = context.Database.GetDbConnection().DataSource;
                sourceConnectionString = context.Database.GetDbConnection().ConnectionString;
            }

            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                _log.Warning("CreateSqliteSnapshotAsync: файл БД не найден по пути {DbPath}", dbPath);
                throw new InvalidOperationException("Не удалось создать резервную копию: файл базы данных не найден.");
            }

            if (!Directory.Exists(targetDirectory))
                Directory.CreateDirectory(targetDirectory);

            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var backupFilePath = Path.Combine(targetDirectory, $"AutoKassa_Backup_{timestamp}.db");
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                using var source = new SqliteConnection(sourceConnectionString);
                // Pooling=false: снимок — разовый файл, который сразу после создания переносится
                // (облачная очередь) или удаляется (ротация); закрытое в пул соединение
                // удерживало бы хендл файла и ломало File.Move/File.Delete (TRAPS §3.15).
                using var dest = new SqliteConnection($"Data Source={backupFilePath};Pooling=false");
                source.Open();
                dest.Open();
                source.BackupDatabase(dest);
                ct.ThrowIfCancellationRequested();
            }, ct).ConfigureAwait(false);

            _log.Information("Снимок базы создан: {BackupFile}", backupFilePath);
            return backupFilePath;
        }

        /// <summary>
        /// Восстановить базу данных из резервной копии
        /// </summary>
        public async Task<bool> RestoreBackupAsync(string backupFilePath, CancellationToken ct = default)
        {
            try
            {
                ct.ThrowIfCancellationRequested();

                if (!File.Exists(backupFilePath))
                {
                    _log.Warning("RestoreBackupAsync: файл бэкапа не найден {BackupFile}", backupFilePath);
                    return false;
                }

                string dbPath;
                using (var context = _contextFactory.CreateDbContext())
                {
                    dbPath = context.Database.GetDbConnection().DataSource;
                }

                if (string.IsNullOrEmpty(dbPath))
                    return false;

                // Сбрасываем пул соединений Microsoft.Data.Sqlite — закрывает все открытые хендлы на файл
                SqliteConnection.ClearAllPools();

                await Task.Run(() => File.Copy(backupFilePath, dbPath, overwrite: true), ct);
                ct.ThrowIfCancellationRequested();

                // Восстановленная копия может иметь устаревшую схему и non-WAL журнал.
                // Используем тот же путь миграции и настройки журнала, что при запуске.
                await MigrateAsync(_contextFactory, ct).ConfigureAwait(false);

                // Перезагружаем настройки из восстановленной и обновлённой БД
                await _settingsLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    _cachedSettings = null;
                    using var settingsContext = _contextFactory.CreateDbContext();
                    _cachedSettings = await settingsContext.AppSettings.FirstOrDefaultAsync(s => s.Id == 1).ConfigureAwait(false) ?? CreateDefaultSettings();
                }
                finally
                {
                    _settingsLock.Release();
                }

                _log.Information("БД восстановлена из бэкапа: {BackupFile}", backupFilePath);
                return true;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Ошибка восстановления из бэкапа {BackupFile}", backupFilePath);
                return false;
            }
        }

        /// <summary>
        /// Защита от path traversal при импорте настроек: разрешаем только пути
        /// внутри профиля пользователя или каталога приложения.
        /// </summary>
        public static string? SanitizeBackupPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var fullPath = Path.GetFullPath(path);
                var userProfile = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                var appDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
                return IsWithinDirectory(fullPath, userProfile) || IsWithinDirectory(fullPath, appDir) ? fullPath : null;
            }
            catch { return null; }
        }

        private static bool IsWithinDirectory(string path, string directory)
        {
            var relative = Path.GetRelativePath(directory, path);
            return relative == "."
                || (!relative.Equals("..", StringComparison.Ordinal)
                    && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative));
        }

        /// <summary>
        /// Запустить авто-бэкап, если подошёл срок
        /// </summary>
        public async Task RunAutoBackupIfDueAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var settings = GetSettings();
            if (!settings.BackupEnabled || string.IsNullOrWhiteSpace(settings.BackupPath))
                return;

            var backupDir = settings.BackupPath;
            var daysSinceLast = GetDaysSinceLastBackup(backupDir);

            if (daysSinceLast >= settings.AutoBackupDays)
                await CreateBackupAsync(backupDir, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Зафиксировать дату последней успешной облачной выгрузки (UTC).
        /// </summary>
        public Task SetYandexDiskLastBackupUtcAsync(DateTime? value, CancellationToken ct = default) =>
            UpdateSettingsAsync(settings => settings.YandexDiskLastBackupUtc = value, ct);

        /// <summary>
        /// Получить дату последнего резервного копирования (async)
        /// </summary>
        public Task<DateTime?> GetLastBackupDateAsync()
        {
            return Task.Run(() =>
            {
                var backupDir = GetSettings().BackupPath;
                if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir))
                    return (DateTime?)null;

                var latest = Directory
                    .GetFiles(backupDir, "AutoKassa_Backup_*.db")
                    .OrderByDescending(f => f)
                    .FirstOrDefault();

                if (latest == null) return (DateTime?)null;

                var name = Path.GetFileNameWithoutExtension(latest);
                var parts = name.Split('_');
                if (parts.Length >= 4 &&
                    DateTime.TryParseExact(parts[2] + "_" + parts[3], "yyyyMMdd_HHmmss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastDate))
                    return (DateTime?)lastDate;

                return (DateTime?)null;
            });
        }

        /// <summary>
        /// Получить путь к файлу базы данных (async)
        /// </summary>
        public async Task<string?> GetDatabasePathAsync()
        {
            using var context = _contextFactory.CreateDbContext();
            return await Task.Run(() => context.Database.GetDbConnection().DataSource).ConfigureAwait(false);
        }

        /// <summary>
        /// Определяет количество дней с последнего бэкапа по имени файла.
        /// Возвращает int.MaxValue если бэкапов нет или папки не существует.
        /// </summary>
        private static int GetDaysSinceLastBackup(string backupDir)
        {
            if (!Directory.Exists(backupDir))
                return int.MaxValue;

            var latest = Directory
                .GetFiles(backupDir, "AutoKassa_Backup_*.db")
                .OrderByDescending(f => f)
                .FirstOrDefault();

            if (latest == null) return int.MaxValue;

            // Имя вида AutoKassa_Backup_yyyyMMdd_HHmmss.db
            var name  = Path.GetFileNameWithoutExtension(latest);
            var parts = name.Split('_');
            if (parts.Length >= 4 &&
                DateTime.TryParseExact(parts[2] + "_" + parts[3], "yyyyMMdd_HHmmss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastDate))
                return (DateTime.Today - lastDate.Date).Days;

            return int.MaxValue;
        }

        /// <summary>
        /// Удаляет старые бэкапы, оставляя не более keepCount последних файлов
        /// </summary>
        private static void CleanupOldBackups(string backupDir, int keepCount)
        {
            if (keepCount <= 0 || !Directory.Exists(backupDir)) return;

            var toDelete = Directory
                .GetFiles(backupDir, "AutoKassa_Backup_*.db")
                .OrderByDescending(f => f)
                .Skip(keepCount);

            foreach (var file in toDelete)
            {
                try { File.Delete(file); }
                catch (Exception ex) { Log.Warning(ex, "Не удалось удалить старый бэкап {File}", file); }
            }
        }

        private static AppSettings CloneSettings(AppSettings source) => new()
        {
            Id = source.Id,
            Version = source.Version,
            PasswordHash = source.PasswordHash,
            SecurityQuestionId = source.SecurityQuestionId,
            SecurityAnswerHash = source.SecurityAnswerHash,
            CustomSecurityQuestion = source.CustomSecurityQuestion,
            AutoLockTimeout = source.AutoLockTimeout,
            AutoLockEnabled = source.AutoLockEnabled,
            Theme = source.Theme,
            DefaultPeriodFilter = source.DefaultPeriodFilter,
            ShowNotifications = source.ShowNotifications,
            ShowOperationsInSidebar = source.ShowOperationsInSidebar,
            DefaultPageSize = source.DefaultPageSize,
            ConfirmDelete = source.ConfirmDelete,
            AutoGenerateReports = source.AutoGenerateReports,
            BackupEnabled = source.BackupEnabled,
            AutoBackupDays = source.AutoBackupDays,
            BackupFrequency = source.BackupFrequency,
            BackupKeepCount = source.BackupKeepCount,
            BackupPath = source.BackupPath,
            YandexDiskBackupEnabled = source.YandexDiskBackupEnabled,
            YandexDiskLastBackupUtc = source.YandexDiskLastBackupUtc,
            RequirePasswordOnStartup = source.RequirePasswordOnStartup,
            PasswordExpireDays = source.PasswordExpireDays,
            Language = source.Language,
            WindowWidth = source.WindowWidth,
            WindowHeight = source.WindowHeight,
            DefaultOperationType = source.DefaultOperationType,
            DefaultIncomeCategoryId = source.DefaultIncomeCategoryId,
            DefaultExpenseCategoryId = source.DefaultExpenseCategoryId,
            DefaultPaymentType = source.DefaultPaymentType,
            InitialBalance = source.InitialBalance,
            CreditCardLimit = source.CreditCardLimit,
            CreditCardCurrentDebt = source.CreditCardCurrentDebt,
            CreditCardInterestRate = source.CreditCardInterestRate,
            CreditCardPaymentDay = source.CreditCardPaymentDay,
            CreditCardLastPaymentDate = source.CreditCardLastPaymentDate,
            CreditCardMinimumPaymentPercent = source.CreditCardMinimumPaymentPercent
        };

        /// <summary>
        /// Создать настройки по умолчанию
        /// </summary>
        private AppSettings CreateDefaultSettings()
        {
            var settings = new AppSettings
            {
                Id = 1,
                PasswordHash = string.Empty,
                AutoLockTimeout = 10,
                AutoLockEnabled = true,
                Theme = "Light",
                DefaultPeriodFilter = "Month",
                ShowNotifications = true,
                ShowOperationsInSidebar = false,
                DefaultPageSize = 20,
                ConfirmDelete = true,
                AutoGenerateReports = false,
                BackupEnabled = false,
                AutoBackupDays = 7,
                BackupFrequency = "Weekly",
                BackupKeepCount = 10,
                YandexDiskBackupEnabled = false,
                YandexDiskLastBackupUtc = null,
                RequirePasswordOnStartup = true,
                PasswordExpireDays = 0,
                Language = "ru-RU",
                WindowWidth = 1200,
                WindowHeight = 700,
                DefaultOperationType = (int)OperationType.Expense,
                DefaultPaymentType = 1,
                CreditCardLimit = 0m,
                CreditCardCurrentDebt = 0m,
                CreditCardInterestRate = 0m,
                CreditCardPaymentDay = 10,
                CreditCardLastPaymentDate = null,
                CreditCardMinimumPaymentPercent = 5m
            };
            using var context = _contextFactory.CreateDbContext();
            context.AppSettings.Add(settings);
            context.SaveChanges();
            return settings;
        }

        #endregion
    }

    /// <summary>
    /// Класс для экспорта/импорта настроек (без паролей)
    /// </summary>
    public class SettingsExportData
    {
        public int SchemaVersion { get; set; }
        public int? AutoLockTimeout { get; set; }
        public bool? AutoLockEnabled { get; set; }
        public string? DefaultPeriodFilter { get; set; }
        public int? DefaultPageSize { get; set; }
        public bool? AutoGenerateReports { get; set; }
        public bool? BackupEnabled { get; set; }
        public int? AutoBackupDays { get; set; }
        public int? BackupKeepCount { get; set; }
        public string? BackupPath { get; set; }
        public bool? YandexDiskBackupEnabled { get; set; }
        public bool? RequirePasswordOnStartup { get; set; }
        public int? DefaultOperationType { get; set; }
        public int? DefaultPaymentType { get; set; }
        public decimal? InitialBalance { get; set; }
        public string? DefaultIncomeCategory { get; set; }
        public string? DefaultExpenseCategory { get; set; }
        public DateTime ExportDate { get; set; }
    }
}

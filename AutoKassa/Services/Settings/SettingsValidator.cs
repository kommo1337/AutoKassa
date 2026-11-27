using AutoKassa.Models;
using AutoKassa.ViewModels;

namespace AutoKassa.Services.Settings
{
    /// <summary>
    /// Реализация валидации значений полей настроек.
    /// </summary>
    public class SettingsValidator : ISettingsValidator
    {
        /// <inheritdoc />
        public IReadOnlyList<string> Validate(SettingsViewModel vm)
        {
            var errors = new List<string>();

            if (vm.AutoLockMinutes < 1 || vm.AutoLockMinutes > 60)
                errors.Add("Время автоблокировки должно быть от 1 до 60 минут");

            if (vm.DefaultPageSize < 10 || vm.DefaultPageSize > 100)
                errors.Add("Количество записей на странице должно быть от 10 до 100");

            if (vm.AutoBackupDays < 1 || vm.AutoBackupDays > 365)
                errors.Add("Интервал резервного копирования должен быть от 1 до 365 дней");

            if (vm.BackupKeepCount < 1 || vm.BackupKeepCount > 100)
                errors.Add("Количество хранимых копий должно быть от 1 до 100");

            if (Math.Abs(vm.InitialBalance) > FinancialLimits.MaxAmount)
                errors.Add($"Начальный баланс не должен превышать {FinancialLimits.MaxAmount} по модулю");

            if (vm.DefaultPaymentType != 1 && vm.DefaultPaymentType != 2)
                errors.Add("Тип оплаты по умолчанию должен быть наличными или безналичными");

            if (vm.SelectedDefaultPeriod is not ("Today" or "Week" or "Month" or "Quarter" or "Year"))
                errors.Add("Выберите корректный период отчётов по умолчанию");

            if (!string.IsNullOrEmpty(vm.BackupPath) && vm.BackupPath.Length > 500)
                errors.Add("Путь резервного копирования не должен превышать 500 символов");
            else if (!string.IsNullOrWhiteSpace(vm.BackupPath) && SettingsService.SanitizeBackupPath(vm.BackupPath) == null)
                errors.Add("Папка резервных копий должна находиться в профиле пользователя или каталоге приложения");

            if (vm.BackupEnabled && string.IsNullOrWhiteSpace(vm.BackupPath))
                errors.Add("Выберите папку для автоматического резервного копирования");

            return errors;
        }
    }
}

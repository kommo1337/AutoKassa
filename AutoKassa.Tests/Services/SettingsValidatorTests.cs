using AutoKassa.Services;
using AutoKassa.Services.Settings;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.Tests.Services.Backup;
using AutoKassa.Tests.Services.Backup.YandexDisk;
using AutoKassa.ViewModels;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Services
{
    public class SettingsValidatorTests
    {
        private static SettingsViewModel CreateValidViewModel()
        {
            // Конструктор SettingsViewModel подписывается на события облачных сервисов —
            // передаём фейки вместо null, подписка на null бросила бы исключение.
            return new SettingsViewModel(
                null!, null!, null!, null!, new FakeDataChangeService(),
                null!, null!, null!, null!, null!,
                new FakeYandexDiskAuthService(), new FakeYandexDiskBackupService(),
                new FakeAutomaticBackupService(), null!, new FakeYandexDiskClientIdStore())
            {
                AutoLockMinutes = 5,
                DefaultPageSize = 50,
                AutoBackupDays = 7,
                BackupKeepCount = 10,
                DefaultPaymentType = 1,
                SelectedDefaultPeriod = "Month"
            };
        }

        [Fact]
        public void Validate_ValidValues_ReturnsNoErrors()
        {
            var validator = new SettingsValidator();
            var vm = CreateValidViewModel();

            var errors = validator.Validate(vm);

            errors.Should().BeEmpty();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(61)]
        public void Validate_AutoLockMinutesOutOfRange_ReturnsError(int value)
        {
            var validator = new SettingsValidator();
            var vm = CreateValidViewModel();
            vm.AutoLockMinutes = value;

            var errors = validator.Validate(vm);

            errors.Should().ContainSingle(e => e.Contains("автоблокировки"));
        }

        [Theory]
        [InlineData(9)]
        [InlineData(101)]
        public void Validate_DefaultPageSizeOutOfRange_ReturnsError(int value)
        {
            var validator = new SettingsValidator();
            var vm = CreateValidViewModel();
            vm.DefaultPageSize = value;

            var errors = validator.Validate(vm);

            errors.Should().ContainSingle(e => e.Contains("записей на странице"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(366)]
        public void Validate_AutoBackupDaysOutOfRange_ReturnsError(int value)
        {
            var validator = new SettingsValidator();
            var vm = CreateValidViewModel();
            vm.AutoBackupDays = value;

            var errors = validator.Validate(vm);

            errors.Should().ContainSingle(e => e.Contains("резервного копирования"));
        }

        [Fact]
        public void Validate_MultipleInvalidValues_ReturnsMultipleErrors()
        {
            var validator = new SettingsValidator();
            var vm = CreateValidViewModel();
            vm.AutoLockMinutes = 0;
            vm.DefaultPageSize = 0;
            vm.AutoBackupDays = 0;

            var errors = validator.Validate(vm);

            errors.Should().HaveCount(3);
        }

        [Fact]
        public void Validate_TooLongBackupPath_ReturnsError()
        {
            var validator = new SettingsValidator();
            var vm = CreateValidViewModel();
            vm.BackupPath = new string('X', 501);

            var errors = validator.Validate(vm);

            errors.Should().ContainSingle(e => e.Contains("500"));
        }
    }
}

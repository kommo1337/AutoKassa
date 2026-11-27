using AutoKassa.Models;
using AutoKassa.Tests.Services.Backup;
using AutoKassa.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AutoKassa.Tests
{
    public class AppLifecycleTests
    {
        [Fact]
        public void ConfigureServices_AllRegistrations_AreValid()
        {
            var services = new ServiceCollection();

            App.ConfigureServices(services);

            var build = () => services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });
            using var provider = build.Should().NotThrow().Subject;
            services.Should().NotContain(d => d.ServiceType == typeof(CounterpartyEditViewModel),
                "VM создаётся вручную с обязательным runtime-параметром Counterparty");
        }

        [Fact]
        public void FatalErrorMessage_DoesNotPromiseLogOrExposeException()
        {
            App.FatalErrorMessage.Should().NotContain("SQLite Error 26");
            App.FatalErrorMessage.Should().Contain("если его удалось создать");
        }

        [Fact]
        public void HandleFatalUiException_ShowsErrorAndShutsDown()
        {
            var shown = false;
            var exitCode = 0;

            var handled = App.HandleFatalUiException(
                new InvalidOperationException("сбой UI"),
                () => shown = true,
                code => exitCode = code);

            handled.Should().BeTrue();
            shown.Should().BeTrue();
            exitCode.Should().Be(1);
        }

        [Theory]
        [InlineData(true, true, true)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        public void ShouldShowStartupLock_RequiresExistingPasswordAndEnabledSetting(bool passwordWasSet, bool required, bool expected)
        {
            var settings = new AppSettings { RequirePasswordOnStartup = required };

            App.ShouldShowStartupLock(settings, passwordWasSet).Should().Be(expected);
        }

        [Fact]
        public void StopAutomaticBackupBeforeExit_WhenTasksRemain_ReturnsFalse()
        {
            var backup = new FakeAutomaticBackupService { StopResult = false };

            App.StopAutomaticBackupBeforeExit(backup).Should().BeFalse();
            backup.StopCallCount.Should().Be(1);
        }
    }
}

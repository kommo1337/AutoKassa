using AutoKassa.Models;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class CounterpartyEditViewModelTests : IDisposable
{
    private readonly TestDbContextFactory _factory;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly CounterpartyService _service;
    private readonly FakeDialogService _dialog = new();
    private readonly FakeToastNotificationService _toast = new();

    public CounterpartyEditViewModelTests()
    {
        (_factory, _connection) = TestDatabase.CreateWithFactory();
        _context = _factory.CreateDbContext();
        _service = new CounterpartyService(_factory, new ReferenceDataCache(_factory, new DataChangeService()), new FakeDebtReceiptService());
    }

    [Fact]
    public void ValidationErrors_AreAttachedToTheirFields()
    {
        using var vm = CreateViewModel();

        vm.Name = " ";
        vm.Phone = new string('1', 21);
        vm.Notes = new string('x', 501);

        vm.NameError.Should().Contain("обязательно");
        vm.PhoneError.Should().Contain("20");
        vm.NotesError.Should().Contain("500");
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void DirtyCancel_DoesNotReportSave()
    {
        using var vm = CreateViewModel();
        var cancelled = false;
        var saved = false;
        vm.Name = "Новый";
        vm.OnCancelled = () => cancelled = true;
        vm.OnSaved = () =>
        {
            saved = true;
            return Task.CompletedTask;
        };
        _dialog.ConfirmationResult = false;

        vm.CancelCommand.Execute(null);
        cancelled.Should().BeFalse();
        saved.Should().BeFalse();
        vm.SavedCounterparty.Should().BeNull();

        _dialog.ConfirmationResult = true;
        vm.CancelCommand.Execute(null);
        cancelled.Should().BeTrue();
        saved.Should().BeFalse();
        _toast.LastSuccess.Should().BeNull();
    }

    [Fact]
    public async Task NewCounterparty_IsAlwaysActiveAndSuccessInvokesOnSaved()
    {
        using var vm = CreateViewModel();
        vm.Name = "Новый контрагент";
        vm.IsActive = false;
        var saved = false;
        vm.OnSaved = () =>
        {
            saved = true;
            return Task.CompletedTask;
        };

        vm.SaveCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => vm.SavedCounterparty != null && saved);

        vm.SavedCounterparty!.IsActive.Should().BeTrue();
        (await _context.Counterparties.SingleAsync()).IsActive.Should().BeTrue();
        _toast.LastSuccess.Should().Be("Контрагент добавлен");
    }

    [Fact]
    public async Task ExistingCounterparty_SaveUsesVersionAndShowsSuccess()
    {
        var existing = TestDatabase.SeedCounterparty(_context, "Исходный");
        using var vm = CreateViewModel(existing);
        vm.Name = "Изменённый";

        vm.SaveCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => vm.SavedCounterparty != null);

        vm.SavedCounterparty!.Version.Should().BeGreaterThan(existing.Version);
        vm.HasUnsavedChanges.Should().BeFalse();
        _toast.LastSuccess.Should().Be("Контрагент сохранён");
        _dialog.LastError.Should().BeNull();
    }

    private CounterpartyEditViewModel CreateViewModel(Counterparty? existing = null)
        => new(_service, _dialog, _toast, existing);

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }
}

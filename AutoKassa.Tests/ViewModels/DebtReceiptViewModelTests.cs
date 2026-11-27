using AutoKassa.Models.Receipts;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class DebtReceiptViewModelTests
{
    private readonly FakeDebtReceiptService _receipts = new();
    private readonly FakeDebtReceiptExportService _exports = new();
    private readonly FakeDebtReceiptPrintService _print = new();
    private readonly FakeDialogService _dialog = new() { ConfirmationResult = true };
    private readonly FakeToastNotificationService _toast = new();

    [Fact]
    public async Task Initialization_IsObservableAndBlocksCommands()
    {
        var gate = new TaskCompletionSource<DebtReceiptDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        _receipts.InitializationGate = gate;
        using var vm = CreateViewModel();

        var initialization = vm.InitializeAsync(1);
        vm.IsBusy.Should().BeTrue();
        vm.IsInitialized.Should().BeFalse();
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
        vm.ExportPdfCommand.CanExecute(null).Should().BeFalse();

        gate.SetResult(_receipts.Document);
        await initialization;

        vm.IsBusy.Should().BeFalse();
        vm.IsInitialized.Should().BeTrue();
        vm.HasUnsavedChanges.Should().BeFalse();
        vm.SaveStatusText.Should().Be("Сохранено");
        vm.ExportPdfCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task DirtyStateAndExplicitSave_AreObservable()
    {
        using var vm = CreateViewModel();
        await vm.InitializeAsync(1);
        vm.Template = "Новый текст {{DebtorName}}";

        vm.HasUnsavedChanges.Should().BeTrue();
        vm.SaveStatusText.Should().Be("Есть несохранённые изменения");
        vm.SaveCommand.CanExecute(null).Should().BeTrue();

        vm.SaveCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => _receipts.SaveCount == 1 && !vm.IsBusy);

        vm.HasUnsavedChanges.Should().BeFalse();
        vm.SaveStatusText.Should().Be("Сохранено");
        _toast.LastSuccess.Should().Be("Расписка сохранена");
    }

    [Fact]
    public async Task ReadOnly_AllowsPreviewAndExportButNotEditing()
    {
        _receipts.Document.IsClosed = true;
        using var vm = CreateViewModel();
        await vm.InitializeAsync(1);

        vm.IsReadOnly.Should().BeTrue();
        vm.IsEditable.Should().BeFalse();
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
        vm.ResetTemplateCommand.CanExecute(null).Should().BeFalse();
        vm.InsertPlaceholderCommand.CanExecute("{{City}}").Should().BeFalse();
        vm.ExportPdfCommand.CanExecute(null).Should().BeTrue();
        vm.PrintCommand.CanExecute(null).Should().BeTrue();
        vm.ClosedNotice.Should().Contain("только для просмотра");
    }

    [Fact]
    public async Task PreviewError_BlocksSaveAndExport()
    {
        using var vm = CreateViewModel();
        await vm.InitializeAsync(1);
        vm.Template = "{{Unknown}}";

        vm.HasPreviewError.Should().BeTrue();
        vm.PreviewError.Should().Contain("Неизвестный placeholder");
        vm.SaveCommand.CanExecute(null).Should().BeFalse();
        vm.ExportPdfCommand.CanExecute(null).Should().BeFalse();
        vm.ExportWordCommand.CanExecute(null).Should().BeFalse();
        vm.PrintCommand.CanExecute(null).Should().BeFalse();

        vm.SaveCommand.Execute(null);
        await Task.Delay(50);
        _receipts.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task PlaceholderCommand_RequestsInsertionAtCursor()
    {
        using var vm = CreateViewModel();
        await vm.InitializeAsync(1);
        string? inserted = null;
        vm.PlaceholderInsertionRequested += placeholder => inserted = placeholder;

        vm.InsertPlaceholderCommand.Execute("{{City}}");

        inserted.Should().Be("{{City}}");
    }

    private DebtReceiptViewModel CreateViewModel()
        => new(_receipts, _exports, _print, _dialog, _toast);
}

using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public sealed class DebtListItemViewModelTests
{
    [Fact]
    public void DisplayLabels_ReflectActiveRepaidAndWrittenOffStates()
    {
        var active = new DebtListItemViewModel(Debt(DebtStatus.Active, 100, 20));
        var repaid = new DebtListItemViewModel(Debt(DebtStatus.Repaid, 100, 100));
        var writtenOff = new DebtListItemViewModel(Debt(DebtStatus.WrittenOff, 100));

        active.AmountLabel.Should().Be("Остаток");
        active.DisplayAmount.Should().Be(80);
        active.StatusText.Should().Be("Активен");
        repaid.AmountLabel.Should().Be("Погашено");
        repaid.DisplayAmount.Should().Be(100);
        repaid.Progress.Should().Be(100);
        writtenOff.AmountLabel.Should().Be("Списано");
        writtenOff.DisplayAmount.Should().Be(100);
        writtenOff.CanWriteOff.Should().BeFalse();
    }

    [Fact]
    public void DueDateText_HandlesNoDateAndOverdue()
    {
        var noDate = new DebtListItemViewModel(Debt(DebtStatus.Active, 100));
        var overdue = new DebtListItemViewModel(Debt(DebtStatus.Active, 100, dueDate: DateTime.Today.AddDays(-3)));

        noDate.DueDateText.Should().Be("Без срока");
        overdue.DueDateText.Should().StartWith("Просрочен на 3 дн.");
        overdue.IsDueDateOverdue.Should().BeTrue();
    }

    [Fact]
    public void Progress_Example150000Paid90000_Is60PercentAndRemaining60000()
    {
        var item = new DebtListItemViewModel(Debt(DebtStatus.Active, 150_000, 90_000));

        item.Debt.RemainingAmount.Should().Be(60_000);
        item.ProgressPercent.Should().Be(60);
        item.ProgressText.Should().Contain("60 %").And.Contain("90");
        item.IsPartiallyRepaid.Should().BeTrue();
    }

    [Fact]
    public async Task RepeatedExpansion_DoesNotStartParallelOrRepeatedLoads()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<DebtPaymentInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var item = new DebtListItemViewModel(Debt(DebtStatus.Active, 100))
        {
            LoadPayments = _ =>
            {
                calls++;
                return gate.Task;
            }
        };

        item.IsExpanded = true;
        item.IsExpanded = false;
        item.IsExpanded = true;
        item.IsPaymentsLoading.Should().BeTrue();
        calls.Should().Be(1);

        gate.SetResult(Array.Empty<DebtPaymentInfo>());
        await TestWaitHelper.WaitUntilAsync(() => item.PaymentsLoaded && !item.IsPaymentsLoading);
        item.IsExpanded = false;
        item.IsExpanded = true;
        await Task.Delay(50);

        calls.Should().Be(1);
        item.ShowEmptyPayments.Should().BeTrue();
    }

    [Fact]
    public async Task PaymentError_IsVisibleAndRetryReloads()
    {
        var calls = 0;
        var item = new DebtListItemViewModel(Debt(DebtStatus.Active, 100))
        {
            LoadPayments = _ =>
            {
                calls++;
                if (calls == 1) throw new IOException("failed");
                return Task.FromResult<IReadOnlyList<DebtPaymentInfo>>(Array.Empty<DebtPaymentInfo>());
            }
        };
        item.IsExpanded = true;
        await TestWaitHelper.WaitUntilAsync(() => item.HasPaymentsLoadError);

        item.RetryPaymentsCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => item.PaymentsLoaded);

        calls.Should().Be(2);
        item.PaymentsLoadError.Should().BeNull();
        item.ShowEmptyPayments.Should().BeTrue();
    }

    private static DebtItem Debt(DebtStatus status, decimal amount, decimal repaid = 0, DateTime? dueDate = null) => new()
    {
        TransactionId = 1,
        Status = status,
        Amount = amount,
        RepaidAmount = repaid,
        Direction = OperationType.Income,
        DebtDueDate = dueDate,
        CategoryName = "Категория",
        CounterpartyName = "Контрагент",
        Date = DateTime.Today
    };
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Reports;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace AutoKassa.Services
{
    /// <summary>
    /// Сервис для работы с долгами (дебиторская / кредиторская задолженность)
    /// </summary>
    public class DebtService : IDebtService
    {
        private static readonly ILogger _log = Log.ForContext<DebtService>();
        private static readonly SemaphoreSlim _writeLock = new(1, 1);

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly Receipts.IDebtReceiptService? _receiptService;

        public DebtService(IDbContextFactory<AppDbContext> contextFactory, Receipts.IDebtReceiptService? receiptService = null)
        {
            _contextFactory = contextFactory;
            _receiptService = receiptService;
        }

        /// <summary>
        /// Получает список долгов с остатком и статусом.
        /// </summary>
        public async Task<IReadOnlyList<DebtItem>> GetDebtsAsync(
            OperationType? direction = null,
            int? counterpartyId = null,
            DebtStatus? status = null,
            int pageNumber = 1,
            int pageSize = int.MaxValue,
            CancellationToken ct = default)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var query = context.Transactions
                .AsNoTracking()
                .Include(t => t.Category)
                .Include(t => t.Counterparty)
                .Where(t => !t.IsDeleted && t.PaymentType == PaymentType.Debt && t.DebtStatus != DebtStatus.NotDebt);

            if (direction.HasValue)
                query = query.Where(t => t.Type == direction.Value);

            if (counterpartyId.HasValue)
                query = query.Where(t => t.CounterpartyId == counterpartyId.Value);

            if (status.HasValue)
                query = query.Where(t => t.DebtStatus == status.Value);

            if (pageNumber < 1)
                pageNumber = 1;
            if (pageSize < 1)
                pageSize = 1;

            query = query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.CreatedAt)
                .ThenByDescending(t => t.Id);

            var skip = (pageNumber - 1L) * pageSize;
            if (skip > int.MaxValue)
                return Array.Empty<DebtItem>();
            query = query.Skip((int)skip).Take(pageSize);

            var debts = await query
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var debtIds = debts.Select(d => d.Id).ToList();

            // Суммы погашений по каждому долгу (только неудалённые операции-погашения)
            var repaidAmounts = await context.DebtPayments
                .AsNoTracking()
                .Where(dp => debtIds.Contains(dp.DebtTransactionId))
                .Where(dp => !dp.RepaymentTransaction.IsDeleted)
                .GroupBy(dp => dp.DebtTransactionId)
                .Select(g => new { DebtId = g.Key, Total = g.Sum(dp => dp.Amount) })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var repaidDict = repaidAmounts.ToDictionary(r => r.DebtId, r => r.Total);

            return debts.Select(t => new DebtItem
            {
                TransactionId = t.Id,
                Date = t.Date,
                DebtDueDate = t.DebtDueDate,
                Amount = t.Amount,
                RepaidAmount = repaidDict.GetValueOrDefault(t.Id),
                Status = t.DebtStatus,
                Direction = t.Type,
                CounterpartyId = t.CounterpartyId,
                CounterpartyName = t.Counterparty?.Name ?? "—",
                CounterpartyType = t.Counterparty?.Type ?? CounterpartyType.Other,
                CategoryName = t.Category?.Name ?? "—",
                Description = t.Description
            }).ToList();
        }

        /// <summary>
        /// Создаёт операцию-погашение для указанного долга.
        /// </summary>
        public async Task<Transaction> RepayAsync(
            int debtTransactionId,
            decimal amount,
            PaymentType paymentType,
            DateTime date,
            string? description = null,
            CancellationToken ct = default)
        {
            if (amount <= 0 || amount > FinancialLimits.MaxAmount)
                throw new ArgumentException($"Сумма погашения должна быть больше нуля и не превышать {FinancialLimits.MaxAmount}", nameof(amount));

            if (paymentType is not (PaymentType.Cash or PaymentType.NonCash))
                throw new ArgumentException("Операция погашения допускает только наличные или безналичные", nameof(paymentType));

            if (date > DateTime.Now)
                throw new ArgumentException("Дата погашения не может быть в будущем", nameof(date));

            if (description?.Length > 500)
                throw new ArgumentException("Описание не должно превышать 500 символов", nameof(description));

            Transaction repayment;
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await using var dbTransaction = await BeginWriteTransactionAsync(context, ct).ConfigureAwait(false);

                var debt = await context.Transactions
                    .Include(t => t.Category)
                    .Include(t => t.Counterparty)
                    .FirstOrDefaultAsync(t => t.Id == debtTransactionId && !t.IsDeleted, ct)
                    .ConfigureAwait(false);

                if (debt == null)
                    throw new InvalidOperationException($"Долг ID={debtTransactionId} не найден");

                if (debt.PaymentType != PaymentType.Debt)
                    throw new InvalidOperationException("Операция не является долгом");

                if (debt.DebtStatus != DebtStatus.Active)
                    throw new InvalidOperationException("Долг не может быть погашён: он уже погашен или списан");

                var repaidBefore = await context.DebtPayments
                    .AsNoTracking()
                    .Where(dp => dp.DebtTransactionId == debtTransactionId && !dp.RepaymentTransaction.IsDeleted)
                    .SumAsync(dp => (decimal?)dp.Amount, ct)
                    .ConfigureAwait(false) ?? 0m;

                var remaining = debt.Amount - repaidBefore;
                if (amount > remaining)
                    throw new InvalidOperationException($"Сумма погашения ({amount:N2}) превышает остаток долга ({remaining:N2})");

                var now = DateTime.Now;
                repayment = new Transaction
                {
                    Date = date,
                    Amount = amount,
                    Type = debt.Type,
                    PaymentType = paymentType,
                    CategoryId = debt.CategoryId,
                    Description = description,
                    CounterpartyId = debt.CounterpartyId,
                    DebtStatus = DebtStatus.NotDebt,
                    CreatedAt = now,
                    IsDeleted = false
                };

                context.Transactions.Add(repayment);
                await context.SaveChangesAsync(ct).ConfigureAwait(false);

                context.DebtPayments.Add(new DebtPayment
                {
                    DebtTransactionId = debtTransactionId,
                    RepaymentTransactionId = repayment.Id,
                    Amount = amount
                });

                var previousStatus = debt.DebtStatus;
                debt.DebtStatus = repaidBefore + amount >= debt.Amount ? DebtStatus.Repaid : DebtStatus.Active;
                debt.UpdatedAt = now;

                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await dbTransaction.CommitAsync(ct).ConfigureAwait(false);

                repayment.Category = debt.Category;
                repayment.Counterparty = debt.Counterparty;

                if (previousStatus != debt.DebtStatus)
                {
                    _log.Information(
                        "Статус долга ID={DebtId} изменён с {OldStatus} на {NewStatus}",
                        debtTransactionId, previousStatus, debt.DebtStatus);
                }

                _log.Information(
                    "Создано погашение ID={RepaymentId} для долга ID={DebtId}, сумма={Amount}",
                    repayment.Id, debtTransactionId, amount);
            }
            finally
            {
                _writeLock.Release();
            }

            if (_receiptService != null)
            {
                try
                {
                    await _receiptService.RefreshAsync(debtTransactionId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.Warning(ex, "Погашение ID={RepaymentId} сохранено, но расписка долга ID={DebtId} не обновлена",
                        repayment.Id, debtTransactionId);
                }
            }

            return repayment;
        }

        public async Task<IReadOnlyList<DebtPaymentInfo>> GetPaymentsAsync(int debtTransactionId, CancellationToken ct = default)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            return await context.DebtPayments.AsNoTracking()
                .Where(p => p.DebtTransactionId == debtTransactionId && !p.RepaymentTransaction.IsDeleted)
                .OrderByDescending(p => p.RepaymentTransaction.Date)
                .ThenByDescending(p => p.RepaymentTransactionId)
                .Select(p => new DebtPaymentInfo
                {
                    TransactionId = p.RepaymentTransactionId,
                    Date = p.RepaymentTransaction.Date,
                    Amount = p.Amount,
                    PaymentType = p.RepaymentTransaction.PaymentType,
                    Description = p.RepaymentTransaction.Description
                })
                .ToListAsync(ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Списывает долг (без создания операции движения денег).
        /// </summary>
        public async Task WriteOffAsync(int debtTransactionId, CancellationToken ct = default)
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await using var dbTransaction = await BeginWriteTransactionAsync(context, ct).ConfigureAwait(false);
                var debt = await context.Transactions
                    .FirstOrDefaultAsync(t => t.Id == debtTransactionId && !t.IsDeleted, ct)
                    .ConfigureAwait(false);

                if (debt == null)
                    throw new InvalidOperationException($"Долг ID={debtTransactionId} не найден");

                if (debt.PaymentType != PaymentType.Debt)
                    throw new InvalidOperationException("Операция не является долгом");

                if (debt.DebtStatus != DebtStatus.Active)
                    throw new InvalidOperationException("Списать можно только активный долг");

                var hasPayments = await context.DebtPayments
                    .AsNoTracking()
                    .AnyAsync(dp => dp.DebtTransactionId == debtTransactionId && !dp.RepaymentTransaction.IsDeleted, ct)
                    .ConfigureAwait(false);

                if (hasPayments)
                    throw new InvalidOperationException("Нельзя списать долг, по которому есть погашения. Удалите погашения перед списанием.");

                debt.DebtStatus = DebtStatus.WrittenOff;
                debt.UpdatedAt = DateTime.Now;

                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await dbTransaction.CommitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            _log.Information("Долг ID={DebtId} списан", debtTransactionId);
        }

        /// <summary>
        /// Получает остаток по долгу.
        /// </summary>
        public async Task<decimal> GetRemainingAmountAsync(int debtTransactionId, CancellationToken ct = default)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var debt = await context.Transactions
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == debtTransactionId && !t.IsDeleted, ct)
                .ConfigureAwait(false);

            if (debt == null)
                throw new InvalidOperationException($"Долг ID={debtTransactionId} не найден");

            if (debt.PaymentType != PaymentType.Debt)
                throw new InvalidOperationException("Операция не является долгом");

            if (debt.DebtStatus == DebtStatus.WrittenOff)
                return 0m;

            var repaid = await context.DebtPayments
                .AsNoTracking()
                .Where(dp => dp.DebtTransactionId == debtTransactionId && !dp.RepaymentTransaction.IsDeleted)
                .SumAsync(dp => (decimal?)dp.Amount, ct)
                .ConfigureAwait(false) ?? 0m;

            return debt.Amount - repaid;
        }

        /// <summary>
        /// Обновляет статус долга после изменения/удаления операции погашения.
        /// </summary>
        public async Task RecalculateStatusAsync(int debtTransactionId, CancellationToken ct = default)
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await using var dbTransaction = await BeginWriteTransactionAsync(context, ct).ConfigureAwait(false);
                var debt = await context.Transactions
                    .FirstOrDefaultAsync(t => t.Id == debtTransactionId && !t.IsDeleted, ct)
                    .ConfigureAwait(false);

                if (debt == null || debt.PaymentType != PaymentType.Debt || debt.DebtStatus == DebtStatus.WrittenOff)
                    return;

                var repaid = await context.DebtPayments
                    .Where(dp => dp.DebtTransactionId == debtTransactionId && !dp.RepaymentTransaction.IsDeleted)
                    .SumAsync(dp => (decimal?)dp.Amount, ct)
                    .ConfigureAwait(false) ?? 0m;

                var previousStatus = debt.DebtStatus;
                var newStatus = repaid >= debt.Amount ? DebtStatus.Repaid : DebtStatus.Active;
                if (previousStatus == newStatus)
                    return;

                debt.DebtStatus = newStatus;
                debt.UpdatedAt = DateTime.Now;
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await dbTransaction.CommitAsync(ct).ConfigureAwait(false);

                _log.Information(
                    "Статус долга ID={DebtId} изменён с {OldStatus} на {NewStatus}",
                    debtTransactionId, previousStatus, newStatus);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private static async Task<SqliteTransaction> BeginWriteTransactionAsync(AppDbContext context, CancellationToken ct)
        {
            await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
            var transaction = ((SqliteConnection)context.Database.GetDbConnection()).BeginTransaction(deferred: false);
            await context.Database.UseTransactionAsync(transaction, ct).ConfigureAwait(false);
            return transaction;
        }
    }
}

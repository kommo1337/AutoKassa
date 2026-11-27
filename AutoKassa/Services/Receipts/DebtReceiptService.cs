using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Models.Receipts;
using Microsoft.EntityFrameworkCore;

namespace AutoKassa.Services.Receipts;

public sealed class DebtReceiptService : IDebtReceiptService
{
    public const string DefaultTemplate = """
        ДОЛГОВАЯ РАСПИСКА

        {{City}}, {{DebtDate}}

        Должник: {{DebtorName}}
        {{DebtorDetails}}

        Кредитор: {{CreditorName}}
        {{CreditorDetails}}

        Подтверждается задолженность по основанию: {{Reason}}.
        Первоначальная сумма задолженности: {{OriginalAmount}} ({{OriginalAmountWords}}).
        Погашено: {{PaidAmount}}.
        Текущий остаток: {{RemainingAmount}} ({{RemainingAmountWords}}).
        Расчёт остатка выполнен на {{AsOfDate}}.
        Срок возврата: {{DueDate}}.

        Должник обязуется погасить указанный остаток задолженности кредитору.

        Должник: __________________ / {{DebtorSignatory}} /
        Кредитор: __________________ / {{CreditorSignatory}} /
        """;

    private static readonly Regex PlaceholderRegex = new(@"\{\{[^{}]*\}\}", RegexOptions.Compiled);
    private static readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly IDbContextFactory<AppDbContext> _contextFactory;

    public DebtReceiptService(IDbContextFactory<AppDbContext> contextFactory)
        => _contextFactory = contextFactory;

    public async Task<DebtReceiptDocument> GetOrCreateAsync(int debtTransactionId, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var document = await BuildAsync(context, debtTransactionId, false, ct).ConfigureAwait(false);
            if (!document.Exists)
            {
                if (document.IsClosed)
                    throw new InvalidOperationException("Для закрытого долга нельзя создать новую расписку");
                if (document.RemainingAmount <= 0)
                    throw new InvalidOperationException("Для долга с нулевым остатком нельзя создать новую расписку");
                await SaveCoreAsync(context, document, ct).ConfigureAwait(false);
            }
            return document;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<DebtReceiptDocument?> GetCurrentAsync(int debtTransactionId, CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var exists = await context.DebtReceipts.AsNoTracking().AnyAsync(r => r.DebtTransactionId == debtTransactionId, ct).ConfigureAwait(false);
        return exists ? await BuildAsync(context, debtTransactionId, false, ct).ConfigureAwait(false) : null;
    }

    public async Task SaveAsync(DebtReceiptDocument document, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        Render(document);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var debt = await context.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == document.DebtTransactionId && !t.IsDeleted, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Долг не найден");
            if (debt.DebtStatus != DebtStatus.Active)
                throw new InvalidOperationException("Для закрытого долга расписка доступна только для просмотра");
            await SaveCoreAsync(context, document, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RefreshAsync(int debtTransactionId, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            if (!await context.DebtReceipts.AsNoTracking().AnyAsync(r => r.DebtTransactionId == debtTransactionId, ct).ConfigureAwait(false))
                return;
            var document = await BuildAsync(context, debtTransactionId, true, ct).ConfigureAwait(false);
            if (document.IsClosed) return;
            await SaveCoreAsync(context, document, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RefreshPartyDetailsAsync(int? counterpartyId = null, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var debtIds = await context.DebtReceipts.AsNoTracking()
                .Where(receipt => !receipt.DebtTransaction.IsDeleted && receipt.DebtTransaction.DebtStatus == DebtStatus.Active)
                .Where(receipt => !counterpartyId.HasValue || receipt.DebtTransaction.CounterpartyId == counterpartyId)
                .Select(receipt => receipt.DebtTransactionId)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var debtId in debtIds)
            {
                var document = await BuildAsync(context, debtId, true, ct).ConfigureAwait(false);
                await SaveCoreAsync(context, document, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public string Render(DebtReceiptDocument document)
    {
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{{DebtorName}}"] = document.DebtorName,
            ["{{CreditorName}}"] = document.CreditorName,
            ["{{DebtorDetails}}"] = document.DebtorDetails,
            ["{{CreditorDetails}}"] = document.CreditorDetails,
            ["{{DebtorSignatory}}"] = document.DebtorSignatory,
            ["{{CreditorSignatory}}"] = document.CreditorSignatory,
            ["{{OriginalAmount}}"] = document.OriginalAmount.ToString("N2", culture) + " ₽",
            ["{{OriginalAmountWords}}"] = RussianMoneyWords.Format(document.OriginalAmount),
            ["{{PaidAmount}}"] = document.PaidAmount.ToString("N2", culture) + " ₽",
            ["{{RemainingAmount}}"] = document.RemainingAmount.ToString("N2", culture) + " ₽",
            ["{{RemainingAmountWords}}"] = RussianMoneyWords.Format(document.RemainingAmount),
            ["{{DebtDate}}"] = document.DebtDate.ToString("dd.MM.yyyy", culture),
            ["{{DueDate}}"] = document.DueDate?.ToString("dd.MM.yyyy", culture) ?? "Срок возврата сторонами не указан",
            ["{{AsOfDate}}"] = document.AsOfDate.ToString("dd.MM.yyyy", culture),
            ["{{Reason}}"] = document.Reason,
            ["{{City}}"] = document.City
        };
        var errors = new List<string>();
        var rendered = PlaceholderRegex.Replace(document.Template ?? string.Empty, match =>
        {
            if (values.TryGetValue(match.Value, out var value)) return value;
            errors.Add(match.Value);
            return match.Value;
        });
        if (rendered.Contains("{{", StringComparison.Ordinal) || rendered.Contains("}}", StringComparison.Ordinal))
            errors.Add("повреждённая разметка");
        if (errors.Count > 0)
            throw new InvalidOperationException("Шаблон содержит неизвестные или повреждённые placeholders: " + string.Join(", ", errors.Distinct()));
        return rendered;
    }

    private static async Task<DebtReceiptDocument> BuildAsync(AppDbContext context, int debtId, bool refreshPartyDetails, CancellationToken ct)
    {
        var debt = await context.Transactions.AsNoTracking().Include(t => t.Counterparty).Include(t => t.Category)
            .FirstOrDefaultAsync(t => t.Id == debtId && !t.IsDeleted && t.PaymentType == PaymentType.Debt, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Долг не найден");
        var profile = await context.OrganizationProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == 1, ct).ConfigureAwait(false) ?? new OrganizationProfile();
        var receipt = await context.DebtReceipts.AsNoTracking().FirstOrDefaultAsync(r => r.DebtTransactionId == debtId, ct).ConfigureAwait(false);
        var paid = await context.DebtPayments.AsNoTracking()
            .Where(p => p.DebtTransactionId == debtId && !p.RepaymentTransaction.IsDeleted)
            .SumAsync(p => (decimal?)p.Amount, ct).ConfigureAwait(false) ?? 0m;
        var counterparty = debt.Counterparty ?? new Counterparty { Name = "Контрагент" };
        var serviceName = profile.LegalName ?? profile.Name ?? "Автосервис";
        var counterpartyName = counterparty.FullName ?? counterparty.Name;
        var debtorIsCounterparty = debt.Type == OperationType.Income;
        var document = new DebtReceiptDocument
        {
            DebtTransactionId = debtId,
            CounterpartyName = counterparty.Name,
            Template = receipt?.Template ?? DefaultTemplate,
            OriginalAmount = debt.Amount,
            PaidAmount = paid,
            RemainingAmount = Math.Max(0, debt.Amount - paid),
            DebtDate = debt.Date,
            DueDate = debt.DebtDueDate,
            AsOfDate = DateTime.Now,
            DebtorName = debtorIsCounterparty ? counterpartyName : serviceName,
            CreditorName = debtorIsCounterparty ? serviceName : counterpartyName,
            DebtorDetails = debtorIsCounterparty ? CounterpartyDetails(counterparty) : ProfileDetails(profile),
            CreditorDetails = debtorIsCounterparty ? ProfileDetails(profile) : CounterpartyDetails(counterparty),
            DebtorSignatory = debtorIsCounterparty ? counterparty.Representative ?? counterpartyName : profile.Signatory ?? serviceName,
            CreditorSignatory = debtorIsCounterparty ? profile.Signatory ?? serviceName : counterparty.Representative ?? counterpartyName,
            Reason = string.IsNullOrWhiteSpace(debt.Description) ? debt.Category?.Name ?? "обязательство" : debt.Description,
            City = profile.City ?? string.Empty,
            IsClosed = debt.DebtStatus != DebtStatus.Active,
            Exists = receipt != null,
            CreatedAt = receipt?.CreatedAt ?? DateTime.Now,
            UpdatedAt = receipt?.UpdatedAt ?? DateTime.Now
        };
        if (receipt != null && (!refreshPartyDetails || document.IsClosed))
        {
            document.DebtorName = receipt.DebtorName ?? document.DebtorName;
            document.CreditorName = receipt.CreditorName ?? document.CreditorName;
            document.DebtorDetails = receipt.DebtorDetails ?? document.DebtorDetails;
            document.CreditorDetails = receipt.CreditorDetails ?? document.CreditorDetails;
            document.DebtorSignatory = receipt.DebtorSignatory ?? document.DebtorSignatory;
            document.CreditorSignatory = receipt.CreditorSignatory ?? document.CreditorSignatory;
            document.Reason = receipt.Reason ?? document.Reason;
            document.City = receipt.City ?? document.City;
        }
        return document;
    }

    private static async Task SaveCoreAsync(AppDbContext context, DebtReceiptDocument document, CancellationToken ct)
    {
        var receipt = await context.DebtReceipts.FirstOrDefaultAsync(r => r.DebtTransactionId == document.DebtTransactionId, ct).ConfigureAwait(false);
        if (receipt == null)
        {
            receipt = new DebtReceipt { DebtTransactionId = document.DebtTransactionId, CreatedAt = DateTime.Now };
            context.DebtReceipts.Add(receipt);
        }
        receipt.Template = document.Template;
        receipt.DebtorName = document.DebtorName;
        receipt.CreditorName = document.CreditorName;
        receipt.DebtorDetails = document.DebtorDetails;
        receipt.CreditorDetails = document.CreditorDetails;
        receipt.DebtorSignatory = document.DebtorSignatory;
        receipt.CreditorSignatory = document.CreditorSignatory;
        receipt.Reason = document.Reason;
        receipt.City = document.City;
        receipt.UpdatedAt = DateTime.Now;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        document.Exists = true;
        document.CreatedAt = receipt.CreatedAt;
        document.UpdatedAt = receipt.UpdatedAt;
    }

    private static string CounterpartyDetails(Counterparty c)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(c.Address)) lines.Add("Адрес: " + c.Address);
        if (!string.IsNullOrWhiteSpace(c.Phone)) lines.Add("Телефон: " + c.Phone);
        if (c.IsOrganization)
        {
            if (!string.IsNullOrWhiteSpace(c.Inn)) lines.Add("ИНН: " + c.Inn);
            if (!string.IsNullOrWhiteSpace(c.Ogrn)) lines.Add("ОГРН: " + c.Ogrn);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(c.PassportSeriesNumber)) lines.Add("Паспорт: " + c.PassportSeriesNumber);
            if (!string.IsNullOrWhiteSpace(c.PassportIssuedBy)) lines.Add("Выдан: " + c.PassportIssuedBy);
            if (c.PassportIssueDate.HasValue) lines.Add("Дата выдачи: " + c.PassportIssueDate.Value.ToString("dd.MM.yyyy"));
            if (!string.IsNullOrWhiteSpace(c.PassportDivisionCode)) lines.Add("Код подразделения: " + c.PassportDivisionCode);
        }
        if (!string.IsNullOrWhiteSpace(c.Representative)) lines.Add("Представитель: " + c.Representative);
        if (!string.IsNullOrWhiteSpace(c.AuthorityBasis)) lines.Add("Основание полномочий: " + c.AuthorityBasis);
        return string.Join(Environment.NewLine, lines);
    }

    private static string ProfileDetails(OrganizationProfile p)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.Address)) lines.Add("Адрес: " + p.Address);
        if (!string.IsNullOrWhiteSpace(p.Inn)) lines.Add("ИНН: " + p.Inn);
        if (!string.IsNullOrWhiteSpace(p.Ogrn)) lines.Add("ОГРН: " + p.Ogrn);
        if (!string.IsNullOrWhiteSpace(p.Phone)) lines.Add("Телефон: " + p.Phone);
        if (!string.IsNullOrWhiteSpace(p.Signatory)) lines.Add("Подписант: " + p.Signatory);
        if (!string.IsNullOrWhiteSpace(p.AuthorityBasis)) lines.Add("Основание полномочий: " + p.AuthorityBasis);
        return string.Join(Environment.NewLine, lines);
    }
}

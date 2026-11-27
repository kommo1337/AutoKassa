using AutoKassa.Models.Enums;

namespace AutoKassa.Models;

public sealed class DebtPaymentInfo
{
    public int TransactionId { get; init; }
    public DateTime Date { get; init; }
    public decimal Amount { get; init; }
    public PaymentType PaymentType { get; init; }
    public string? Description { get; init; }
}

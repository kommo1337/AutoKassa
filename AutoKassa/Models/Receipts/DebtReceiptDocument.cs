namespace AutoKassa.Models.Receipts;

public sealed class DebtReceiptDocument
{
    public int DebtTransactionId { get; set; }
    public string CounterpartyName { get; set; } = string.Empty;
    public string Template { get; set; } = string.Empty;
    public string DebtorName { get; set; } = string.Empty;
    public string CreditorName { get; set; } = string.Empty;
    public string DebtorDetails { get; set; } = string.Empty;
    public string CreditorDetails { get; set; } = string.Empty;
    public string DebtorSignatory { get; set; } = string.Empty;
    public string CreditorSignatory { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public decimal OriginalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public DateTime DebtDate { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime AsOfDate { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool IsClosed { get; set; }
    public bool Exists { get; set; }
}

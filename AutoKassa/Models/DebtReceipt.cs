using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AutoKassa.Models;

[Table("DebtReceipts")]
public class DebtReceipt
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int DebtTransactionId { get; set; }

    [ForeignKey(nameof(DebtTransactionId))]
    public Transaction DebtTransaction { get; set; } = null!;

    [Required]
    public string Template { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? DebtorName { get; set; }

    [MaxLength(300)]
    public string? CreditorName { get; set; }

    public string? DebtorDetails { get; set; }

    public string? CreditorDetails { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }

    [MaxLength(100)]
    public string? City { get; set; }

    [MaxLength(200)]
    public string? DebtorSignatory { get; set; }

    [MaxLength(200)]
    public string? CreditorSignatory { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

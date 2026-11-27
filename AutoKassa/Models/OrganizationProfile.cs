using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AutoKassa.Models;

[Table("OrganizationProfiles")]
public class OrganizationProfile
{
    [Key]
    public int Id { get; set; } = 1;

    [MaxLength(200)]
    public string? Name { get; set; }

    [MaxLength(300)]
    public string? LegalName { get; set; }

    [MaxLength(20)]
    public string? Inn { get; set; }

    [MaxLength(20)]
    public string? Ogrn { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    [MaxLength(100)]
    public string? City { get; set; }

    [MaxLength(30)]
    public string? Phone { get; set; }

    [MaxLength(200)]
    public string? Signatory { get; set; }

    [MaxLength(300)]
    public string? AuthorityBasis { get; set; }
}

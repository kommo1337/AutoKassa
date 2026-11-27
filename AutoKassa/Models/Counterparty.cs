using AutoKassa.Models.Enums;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AutoKassa.Models
{
    /// <summary>
    /// Контрагент (клиент, филиал, поставщик и т.д.)
    /// </summary>
    [Table("Counterparties")]
    public class Counterparty
    {
        /// <summary>
        /// Уникальный идентификатор контрагента
        /// </summary>
        [Key]
        public int Id { get; set; }

        [ConcurrencyCheck]
        public int Version { get; set; }

        /// <summary>
        /// Название контрагента
        /// </summary>
        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Тип контрагента
        /// </summary>
        [Required]
        public CounterpartyType Type { get; set; }

        /// <summary>
        /// Номер телефона контрагента
        /// </summary>
        [MaxLength(20)]
        public string? Phone { get; set; }

        /// <summary>
        /// Примечания к контрагенту
        /// </summary>
        [MaxLength(500)]
        public string? Notes { get; set; }

        public bool IsOrganization { get; set; }

        [MaxLength(300)]
        public string? FullName { get; set; }

        [MaxLength(500)]
        public string? Address { get; set; }

        [MaxLength(20)]
        public string? Inn { get; set; }

        [MaxLength(20)]
        public string? Ogrn { get; set; }

        [MaxLength(30)]
        public string? PassportSeriesNumber { get; set; }

        [MaxLength(300)]
        public string? PassportIssuedBy { get; set; }

        public DateTime? PassportIssueDate { get; set; }

        [MaxLength(20)]
        public string? PassportDivisionCode { get; set; }

        [MaxLength(200)]
        public string? Representative { get; set; }

        [MaxLength(300)]
        public string? AuthorityBasis { get; set; }

        /// <summary>
        /// Признак активности контрагента
        /// </summary>
        [Required]
        public bool IsActive { get; set; } = true;

        /// <summary>
        /// Дата создания записи
        /// </summary>
        [Required]
        public DateTime CreatedAt { get; set; }

        /// <summary>
        /// Операции, связанные с контрагентом
        /// </summary>
        public virtual ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
    }
}

using AutoKassa.Models.Enums;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AutoKassa.Models
{
    /// <summary>
    /// Категория финансовых операций
    /// </summary>
    [Table("Categories")]
    public class Category
    {
        /// <summary>
        /// Уникальный идентификатор категории
        /// </summary>
        [Key]
        public int Id { get; set; }

        /// <summary>
        /// Название категории
        /// </summary>
        [Required]
        [MaxLength(100)]
        public string Name { get; set; }

        /// <summary>
        /// Тип категории (Доход/Расход)
        /// </summary>
        [Required]
        public OperationType Type { get; set; }

        /// <summary>
        /// Активность категории (для деактивации вместо удаления)
        /// </summary>
        [Required]
        public bool IsActive { get; set; }

        /// <summary>
        /// Признак системной категории (предустановленная, нельзя удалить)
        /// </summary>
        [Required]
        public bool IsSystem { get; set; }

        /// <summary>
        /// Цвет категории в формате HEX (например, #6366f1)
        /// </summary>
        [Required]
        [MaxLength(7)]
        public string Color { get; set; } = string.Empty;

        /// <summary>
        /// Порядок сортировки
        /// </summary>
        public int SortOrder { get; set; }

        /// <summary>
        /// Дата создания категории
        /// </summary>
        [Required]
        public DateTime CreatedAt { get; set; }

        /// <summary>
        /// Навигационное свойство - операции данной категории
        /// </summary>
        public virtual ICollection<Transaction> Transactions { get; set; }

        public Category()
        {
            Transactions = new List<Transaction>();
        }
    }
}
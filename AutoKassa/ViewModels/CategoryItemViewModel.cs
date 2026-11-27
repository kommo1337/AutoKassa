using AutoKassa.Helpers;
using AutoKassa.Models;
using AutoKassa.Services;
using System.Collections.Generic;
using System.Windows.Input;

namespace AutoKassa.ViewModels
{
    public class CategoryItemViewModel : ViewModelBase
    {
        private readonly ICategoryService _categoryService;
        private readonly IToastNotificationService _toastService;
        private string _name;
        private string _color;
        private bool _isRenaming;
        private bool _isColorPickerOpen;
        private string _originalName;

        public static readonly List<string> PresetColors = new()
        {
            "#6366f1", "#f59e0b", "#14b8a6", "#94a3b8", "#ec4899",
            "#f97316", "#8b5cf6", "#06b6d4", "#84cc16", "#ef4444",
            "#10b981", "#3b82f6"
        };

        public CategoryItemViewModel(
            Category model,
            ICategoryService categoryService,
            Action<CategoryItemViewModel> onDelete,
            IToastNotificationService toastService)
        {
            Model = model;
            _categoryService = categoryService;
            _toastService = toastService;
            _name = model.Name;
            _color = model.Color;

            StartRenameCommand = new RelayCommand(_ => StartRename());
            CommitRenameCommand = new AsyncRelayCommand(CommitRenameAsync);
            CancelRenameCommand = new RelayCommand(_ => CancelRename());
            ToggleColorPickerCommand = new RelayCommand(_ => IsColorPickerOpen = !IsColorPickerOpen);
            SelectColorCommand = new AsyncRelayCommand<object>(p => SelectColorAsync(p as string));
            DeleteCommand = new RelayCommand(_ => onDelete?.Invoke(this));
        }

        public Category Model { get; }

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                    ValidateName();
            }
        }

        public string Color
        {
            get => _color;
            set => SetProperty(ref _color, value);
        }

        public bool IsRenaming
        {
            get => _isRenaming;
            set => SetProperty(ref _isRenaming, value);
        }

        public bool IsColorPickerOpen
        {
            get => _isColorPickerOpen;
            set => SetProperty(ref _isColorPickerOpen, value);
        }

        public bool IsSystem => Model.IsSystem;
        public bool IsActive => Model.IsActive;
        public bool CanRename => !IsSystem;
        public bool CanDelete => !IsSystem;

        public ICommand StartRenameCommand { get; }
        public ICommand CommitRenameCommand { get; }
        public ICommand CancelRenameCommand { get; }
        public ICommand ToggleColorPickerCommand { get; }
        public ICommand SelectColorCommand { get; }
        public ICommand DeleteCommand { get; }

        private void StartRename()
        {
            if (!CanRename) return;
            _originalName = Name;
            IsRenaming = true;
        }

        private async Task CommitRenameAsync()
        {
            var trimmed = Name?.Trim();
            if (string.IsNullOrEmpty(trimmed) || HasErrors)
            {
                Name = _originalName;
                IsRenaming = false;
                ClearErrors(nameof(Name));
                return;
            }

            if (trimmed == _originalName)
            {
                IsRenaming = false;
                return;
            }

            Name = trimmed;
            Model.Name = trimmed;
            try
            {
                await _categoryService.UpdateAsync(Model);
                IsRenaming = false;
            }
            catch (InvalidOperationException ex)
            {
                // Бизнес-правило из сервиса — текст уже понятен пользователю
                Name = _originalName;
                Model.Name = _originalName;
                _toastService.ShowError(ex.Message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ошибка переименования категории {CategoryId}", Model.Id);
                Name = _originalName;
                Model.Name = _originalName;
                _toastService.ShowError("Не удалось переименовать категорию");
            }
        }

        private void ValidateName()
        {
            const int MaxNameLength = 100;

            if ((_name ?? string.Empty).Trim().Length > MaxNameLength)
                SetErrors(nameof(Name), new[] { $"Название категории не должно превышать {MaxNameLength} символов" });
            else
                ClearErrors(nameof(Name));
        }

        private void CancelRename()
        {
            Name = _originalName;
            IsRenaming = false;
        }

        private async Task SelectColorAsync(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return;

            var previousColor = Color;
            Color = hex;
            Model.Color = hex;
            IsColorPickerOpen = false;
            try
            {
                await _categoryService.UpdateAsync(Model);
            }
            catch (InvalidOperationException ex)
            {
                // Бизнес-правило из сервиса — текст уже понятен пользователю
                Color = previousColor;
                Model.Color = previousColor;
                _toastService.ShowError(ex.Message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ошибка изменения цвета категории {CategoryId}", Model.Id);
                Color = previousColor;
                Model.Color = previousColor;
                _toastService.ShowError("Не удалось изменить цвет категории");
            }
        }
    }
}

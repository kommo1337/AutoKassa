using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoKassa.ViewModels;

namespace AutoKassa.Views;

public partial class DebtReceiptView : UserControl
{
    private DebtReceiptViewModel? _viewModel;

    public DebtReceiptView()
    {
        InitializeComponent();
        DataContextChanged += DebtReceiptView_DataContextChanged;
    }

    private void DebtReceiptView_Loaded(object sender, RoutedEventArgs e) => Attach(DataContext as DebtReceiptViewModel);

    private void DebtReceiptView_Unloaded(object sender, RoutedEventArgs e) => Attach(null);

    private void DebtReceiptView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Attach(e.NewValue as DebtReceiptViewModel);
    }

    private void Attach(DebtReceiptViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel)) return;
        if (_viewModel != null) _viewModel.PlaceholderInsertionRequested -= InsertPlaceholder;
        _viewModel = viewModel;
        if (_viewModel != null) _viewModel.PlaceholderInsertionRequested += InsertPlaceholder;
    }

    private void InsertPlaceholder(string placeholder)
    {
        var text = TemplateTextBox.Text ?? string.Empty;
        var start = Math.Clamp(TemplateTextBox.SelectionStart, 0, text.Length);
        var length = Math.Clamp(TemplateTextBox.SelectionLength, 0, text.Length - start);
        TemplateTextBox.Text = text.Remove(start, length).Insert(start, placeholder);
        TemplateTextBox.CaretIndex = start + placeholder.Length;
        TemplateTextBox.Focus();
    }

    private void DebtReceiptView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not DebtReceiptViewModel viewModel) return;
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            Execute(viewModel.SaveCommand, e);
        else if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
            Execute(viewModel.PrintCommand, e);
        else if (e.Key == Key.Escape)
            Execute(viewModel.CancelCommand, e);
    }

    private static void Execute(ICommand command, KeyEventArgs e)
    {
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }
}

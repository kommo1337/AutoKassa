using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoKassa.ViewModels;

namespace AutoKassa.Views;

public partial class DebtEditView : UserControl
{
    public DebtEditView() => InitializeComponent();

    private async void DebtEditView_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is DebtEditViewModel viewModel)
            {
                await viewModel.Initialization;
                AmountTextBox.Focus();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Ошибка установки фокуса в редакторе долга");
        }
    }

    private void DebtEditView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not DebtEditViewModel viewModel) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            Execute(viewModel.SaveCommand, e);
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift && !viewModel.IsEditMode)
            Execute(viewModel.SaveAndAddNextCommand, e);
        else if (e.Key == Key.Escape)
            Execute(viewModel.CancelCommand, e);
    }

    private static void Execute(ICommand command, KeyEventArgs e)
    {
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }
}

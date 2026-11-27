using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutoKassa.ViewModels;

namespace AutoKassa.Views;

public partial class DebtsView : UserControl
{
    public DebtsView() => InitializeComponent();

    private void OpenDebtMenu(object sender, RoutedEventArgs e) => OpenMenu(sender);

    private void OpenCounterpartyMenu(object sender, RoutedEventArgs e) => OpenMenu(sender);

    private static void OpenMenu(object sender)
    {
        if (sender is not Button button || button.ContextMenu == null) return;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void DebtList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox && listBox.SelectedItem != null)
            listBox.ScrollIntoView(listBox.SelectedItem);
    }

    private void DebtsView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not DebtsViewModel viewModel || viewModel.IsModalOpen) return;
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox or DatePicker) return;

        if (e.Key == Key.F2)
        {
            Execute(viewModel.EditDebtCommand, viewModel.SelectedDebt);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete)
        {
            Execute(viewModel.DeleteDebtCommand, viewModel.SelectedDebt);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Enter or Key.Space && Keyboard.FocusedElement is not ButtonBase)
        {
            Execute(viewModel.ToggleSelectedDebtCommand, viewModel.SelectedDebt);
            e.Handled = true;
        }
    }

    private static void Execute(ICommand command, object? parameter)
    {
        if (command.CanExecute(parameter)) command.Execute(parameter);
    }
}

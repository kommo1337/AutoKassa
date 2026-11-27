using System.Windows.Controls;
using System.Windows.Input;
using AutoKassa.ViewModels;

namespace AutoKassa.Views;

public partial class CounterpartyEditView : UserControl
{
    public CounterpartyEditView() => InitializeComponent();

    private void CounterpartyEditView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not CounterpartyEditViewModel viewModel) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            Execute(viewModel.SaveCommand, e);
        else if (e.Key == Key.Escape)
            Execute(viewModel.CancelCommand, e);
    }

    private static void Execute(ICommand command, KeyEventArgs e)
    {
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }
}

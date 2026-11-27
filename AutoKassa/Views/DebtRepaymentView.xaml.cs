using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoKassa.ViewModels;

namespace AutoKassa.Views;

public partial class DebtRepaymentView : UserControl
{
    private static readonly Regex InvalidAmountCharacters = new(@"[^0-9,.\s]");

    public DebtRepaymentView()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(AmountTextBox, AmountTextBox_Paste);
    }

    private void AmountTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = InvalidAmountCharacters.IsMatch(e.Text);

    private void AmountTextBox_Paste(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.SourceDataObject.GetDataPresent(DataFormats.Text, true)) return;
        var text = e.SourceDataObject.GetData(DataFormats.Text, true) as string;
        if (text != null && InvalidAmountCharacters.IsMatch(text)) e.CancelCommand();
    }

    private void DebtRepaymentView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not DebtRepaymentViewModel viewModel) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            Execute(viewModel.RepayCommand, e);
        else if (e.Key == Key.Escape)
            Execute(viewModel.CancelCommand, e);
    }

    private static void Execute(ICommand command, KeyEventArgs e)
    {
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }
}

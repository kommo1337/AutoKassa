using System.Windows;
using AutoKassa.ViewModels;

namespace AutoKassa.Views;

public partial class OrganizationProfileEditView : Window
{
    private readonly OrganizationProfileEditViewModel _viewModel;
    public OrganizationProfileEditView(OrganizationProfileEditViewModel viewModel)
    {
        InitializeComponent(); _viewModel = viewModel; DataContext = viewModel;
        viewModel.OnClose = result => { DialogResult = result; Close(); };
        Closed += (_, _) => { viewModel.OnClose = null; viewModel.Dispose(); };
    }
}

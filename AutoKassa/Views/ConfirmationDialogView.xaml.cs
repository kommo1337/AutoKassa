using System.Windows;

namespace AutoKassa.Views
{
    public partial class ConfirmationDialogView : Window
    {
        private ConfirmationDialogView(string message, string title)
        {
            InitializeComponent();
            TitleText.Text = title;
            MessageText.Text = message;
        }

        public static bool Show(Window? owner, string message, string title)
        {
            var dialog = new ConfirmationDialogView(message, title);
            if (owner != null)
                dialog.Owner = owner;
            return dialog.ShowDialog() == true;
        }

        private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}

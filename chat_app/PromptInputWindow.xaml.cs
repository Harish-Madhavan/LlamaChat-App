using System.Windows;

namespace LlamaChatApp;

public partial class PromptInputWindow : Window
{
    public string? Result { get; private set; }

    public PromptInputWindow(string title, string label)
    {
        InitializeComponent();
        Title = title;
        PromptLabel.Text = label;

        if (Application.Current?.MainWindow != null)
        {
            Owner = Application.Current.MainWindow;
        }

        Loaded += (_, _) => InputTextBox.Focus();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = null;
        Close();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputTextBox.Text))
        {
            MessageBox.Show("Input cannot be empty.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Result = InputTextBox.Text.Trim();
        Close();
    }
}

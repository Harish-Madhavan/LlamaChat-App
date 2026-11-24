using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LlamaChatApp.Services;

public class DialogService : IDialogService
{
    public string? ShowOpenFileDialog(string filter, string title)
    {
        var openFileDialog = new OpenFileDialog
        {
            Filter = filter,
            Title = title
        };
        return openFileDialog.ShowDialog() == true ? openFileDialog.FileName : null;
    }

    public string? ShowSaveFileDialog(string filter, string title)
    {
        var saveFileDialog = new SaveFileDialog
        {
            Filter = filter,
            Title = title
        };
        return saveFileDialog.ShowDialog() == true ? saveFileDialog.FileName : null;
    }

    public void ShowErrorDialog(string message, string title = "Error")
    {
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public void ShowMessageDialog(string message, string title = "Information")
    {
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public string? ShowPromptInputDialog(string title, string label)
    {
        if (Application.Current == null) return null;

        string? result = null;
        void ShowModal()
        {
            var inputWindow = new Window
            {
                Title = title,
                Width = 320,
                Height = 150,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Application.Current?.MainWindow,
                ResizeMode = ResizeMode.NoResize,
                Background = Application.Current?.Resources["WindowBackgroundBrush"] as Brush ?? Brushes.White,
                BorderThickness = new Thickness(1),
                BorderBrush = Application.Current?.Resources["BorderBrush"] as Brush ?? Brushes.Gray
            };

            var grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var textBlock = new TextBlock
            {
                Text = label,
                Foreground = Application.Current?.Resources["PrimaryTextBrush"] as Brush ?? Brushes.Black,
                Margin = new Thickness(0, 0, 0, 8),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12
            };
            Grid.SetRow(textBlock, 0);
            grid.Children.Add(textBlock);

            var textBox = new TextBox
            {
                Height = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = Application.Current?.Resources["ControlBackgroundBrush"] as Brush ?? Brushes.White,
                Foreground = Application.Current?.Resources["PrimaryTextBrush"] as Brush ?? Brushes.Black,
                BorderBrush = Application.Current?.Resources["ControlBorderBrush"] as Brush ?? Brushes.Gray
            };
            Grid.SetRow(textBox, 1);
            grid.Children.Add(textBox);

            var buttonsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            Grid.SetRow(buttonsPanel, 2);

            var cancelButton = new Button { Content = "Cancel", Width = 70, Height = 26, Margin = new Thickness(0, 0, 8, 0) };
            cancelButton.Click += (s, e) => inputWindow.Close();

            var okButton = new Button
            {
                Content = "Save",
                Width = 70,
                Height = 26,
                IsDefault = true,
                Style = Application.Current?.Resources["AccentButtonStyle"] as Style
            };
            okButton.Click += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(textBox.Text))
                {
                    result = textBox.Text.Trim();
                    inputWindow.Close();
                }
                else
                {
                    MessageBox.Show("Input cannot be empty.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };

            buttonsPanel.Children.Add(cancelButton);
            buttonsPanel.Children.Add(okButton);
            grid.Children.Add(buttonsPanel);

            inputWindow.Content = grid;
            inputWindow.ShowDialog();
        }

        if (Application.Current.Dispatcher.CheckAccess())
        {
            ShowModal();
        }
        else
        {
            Application.Current.Dispatcher.Invoke(ShowModal);
        }

        return result;
    }

    public PdfImportResult ShowPdfImportDialog(string filePath, int pageCount)
    {
        if (Application.Current == null) return new PdfImportResult(false, true, 1, pageCount);

        PdfImportResult result = new PdfImportResult(false, true, 1, pageCount);
        void ShowModal()
        {
            var dialog = new PdfImportWindow(filePath, pageCount);
            dialog.ShowDialog();
            result = new PdfImportResult(dialog.Success, dialog.ImportAll, dialog.StartPage, dialog.EndPage);
        }

        if (Application.Current.Dispatcher.CheckAccess())
        {
            ShowModal();
        }
        else
        {
            Application.Current.Dispatcher.Invoke(ShowModal);
        }

        return result;
    }
}
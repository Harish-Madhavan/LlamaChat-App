using System;
using System.IO;
using System.Windows;

namespace LlamaChatApp;

public partial class PdfImportWindow : Window
{
    private readonly int _maxPages;

    public bool ImportAll { get; private set; } = true;
    public int StartPage { get; private set; } = 1;
    public int EndPage { get; private set; } = 1;
    public bool Success { get; private set; } = false;

    public PdfImportWindow(string filePath, int pageCount)
    {
        InitializeComponent();
        
        _maxPages = pageCount;
        FileNameText.Text = Path.GetFileName(filePath);
        
        long fileSize = 0;
        try
        {
            fileSize = new FileInfo(filePath).Length / 1024;
        }
        catch { }

        int estTokens = pageCount * 350;
        FileInfoText.Text = $"Pages: {pageCount}  |  Size: {fileSize:N0} KB  |  Est. Tokens: ~{estTokens:N0}";

        StartPageBox.Text = "1";
        EndPageBox.Text = pageCount.ToString();
        
        ImportAll = true;
        Success = false;

        // MainWindow is null in unit tests / before startup; only set an owner when one exists.
        if (Application.Current?.MainWindow != null)
        {
            Owner = Application.Current.MainWindow;
        }
    }

    private void Radio_Checked(object sender, RoutedEventArgs e)
    {
        if (RangeGrid != null)
        {
            RangeGrid.IsEnabled = RangeRadio.IsChecked == true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Success = false;
        Close();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (AllPagesRadio.IsChecked == true)
        {
            ImportAll = true;
            StartPage = 1;
            EndPage = _maxPages;
        }
        else
        {
            ImportAll = false;
            if (!int.TryParse(StartPageBox.Text, out int start) || start < 1 || start > _maxPages)
            {
                MessageBox.Show($"Start page must be a number between 1 and {_maxPages}.", "Invalid Input", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!int.TryParse(EndPageBox.Text, out int end) || end < start || end > _maxPages)
            {
                MessageBox.Show($"End page must be a number between the start page and {_maxPages}.", "Invalid Input", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            StartPage = start;
            EndPage = end;
        }
        
        Success = true;
        Close();
    }
}

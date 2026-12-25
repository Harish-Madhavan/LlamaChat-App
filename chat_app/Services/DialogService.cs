using Microsoft.Win32;
using System.Windows;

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

    public string? ShowSelectFolderDialog(string title)
    {
        var folderDialog = new OpenFolderDialog
        {
            Title = title
        };
        return folderDialog.ShowDialog() == true ? folderDialog.FolderName : null;
    }

    public bool ShowConfirmationDialog(string message, string title = "Confirm")
    {
        bool approved = false;
        UiThreadHelper.Run(() =>
        {
            approved = MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        });
        return approved;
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
        UiThreadHelper.Run(() =>
        {
            var dialog = new PromptInputWindow(title, label);
            dialog.ShowDialog();
            result = dialog.Result;
        });

        return result;
    }

    public PdfImportResult ShowPdfImportDialog(string filePath, int pageCount)
    {
        if (Application.Current == null) return new PdfImportResult(false, true, 1, pageCount);

        PdfImportResult result = new PdfImportResult(false, true, 1, pageCount);
        UiThreadHelper.Run(() =>
        {
            var dialog = new PdfImportWindow(filePath, pageCount);
            dialog.ShowDialog();
            result = new PdfImportResult(dialog.Success, dialog.ImportAll, dialog.StartPage, dialog.EndPage);
        });

        return result;
    }
}
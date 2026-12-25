namespace LlamaChatApp.Services;

public record PdfImportResult(bool Success, bool ImportAll, int StartPage, int EndPage);

public interface IDialogService
{
    string? ShowOpenFileDialog(string filter, string title);
    string? ShowSaveFileDialog(string filter, string title);
    string? ShowSelectFolderDialog(string title);
    bool ShowConfirmationDialog(string message, string title = "Confirm");
    void ShowErrorDialog(string message, string title = "Error");
    void ShowMessageDialog(string message, string title = "Information");
    string? ShowPromptInputDialog(string title, string label);
    PdfImportResult ShowPdfImportDialog(string filePath, int pageCount);
}
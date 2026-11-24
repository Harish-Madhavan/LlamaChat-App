using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public interface IPdfService
{
    Task<string> ExtractTextAsync(string filePath);
    Task<string> ExtractTextAsync(string filePath, int startPage, int endPage);
    Task<int> GetPageCountAsync(string filePath);
}
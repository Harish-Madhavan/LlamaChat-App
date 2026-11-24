using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UglyToad.PdfPig;

namespace LlamaChatApp.Services;

public class PdfService : IPdfService
{
    private readonly ILogger<PdfService> _logger;

    public PdfService(ILogger<PdfService> logger)
    {
        _logger = logger;
    }

    public async Task<string> ExtractTextAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            _logger.LogError("PDF file not found at {Path}", filePath);
            throw new FileNotFoundException("PDF file not found.", filePath);
        }

        return await Task.Run(() =>
        {
            _logger.LogInformation("Extracting text from PDF: {Path}", filePath);
            var sb = new StringBuilder();
            try
            {
                using var document = PdfDocument.Open(filePath);
                foreach (var page in document.GetPages())
                {
                    sb.AppendLine(page.Text);
                }
                _logger.LogInformation("Successfully extracted {Length} characters from PDF.", sb.Length);
                return sb.ToString();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error extracting text from PDF: {Path}", filePath);
                throw;
            }
        }).ConfigureAwait(false);
    }

    public async Task<int> GetPageCountAsync(string filePath)
    {
        if (!File.Exists(filePath)) return 0;
        return await Task.Run(() =>
        {
            try
            {
                using var document = PdfDocument.Open(filePath);
                return document.NumberOfPages;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting page count from PDF: {Path}", filePath);
                return 0;
            }
        }).ConfigureAwait(false);
    }

    public async Task<string> ExtractTextAsync(string filePath, int startPage, int endPage)
    {
        if (!File.Exists(filePath))
        {
            _logger.LogError("PDF file not found at {Path}", filePath);
            throw new FileNotFoundException("PDF file not found.", filePath);
        }

        // Normalise inverted ranges instead of silently returning empty text.
        if (startPage > endPage) (startPage, endPage) = (endPage, startPage);

        return await Task.Run(() =>
        {
            _logger.LogInformation("Extracting text from PDF pages {Start}-{End}: {Path}", startPage, endPage, filePath);
            var sb = new StringBuilder();
            try
            {
                using var document = PdfDocument.Open(filePath);
                int pageCount = document.NumberOfPages;
                
                int start = Math.Max(1, startPage);
                int end = Math.Min(pageCount, endPage);

                if (start > end)
                {
                    _logger.LogWarning("Requested PDF page range {Start}-{End} is outside 1-{PageCount}: {Path}", startPage, endPage, pageCount, filePath);
                    return string.Empty;
                }

                for (int i = start; i <= end; i++)
                {
                    var page = document.GetPage(i);
                    sb.AppendLine(page.Text);
                }
                _logger.LogInformation("Successfully extracted {Length} characters from PDF pages {Start}-{End}.", sb.Length, start, end);
                return sb.ToString();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error extracting text from PDF: {Path}", filePath);
                throw;
            }
        }).ConfigureAwait(false);
    }
}
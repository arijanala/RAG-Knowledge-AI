using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using RAG.Knowledge.AI.Infrastructure.Text;
using RAG.Knowledge.AI.Options;

namespace RAG.Knowledge.AI.Infrastructure.Pdf;

/// <summary>Runs local Tesseract OCR for PDF pages that PdfPig could not extract text from.</summary>
public sealed class OcrFallbackTextExtractor : IPdfTextExtractor
{
    private static readonly SemaphoreSlim OcrGate = new(1, 1);
    private readonly PdfPigTextExtractor _textExtractor;
    private readonly PdfOptions _options;
    private readonly ILogger<OcrFallbackTextExtractor> _log;

    public OcrFallbackTextExtractor(
        PdfPigTextExtractor textExtractor,
        IOptions<PdfOptions> options,
        ILogger<OcrFallbackTextExtractor> log)
    {
        _textExtractor = textExtractor;
        _options = options.Value;
        _log = log;
    }

    public PdfContent Extract(Stream stream, int maxPages = 0)
    {
        if (!_options.OcrFallback)
            return _textExtractor.Extract(stream, maxPages);

        using var buffer = new MemoryStream();
        if (stream.CanSeek) stream.Position = 0;
        stream.CopyTo(buffer);
        var pdfBytes = buffer.ToArray();
        var extracted = _textExtractor.Extract(new MemoryStream(pdfBytes, writable: false), maxPages);
        var pageLimit = maxPages > 0 ? maxPages : _options.MaxPages;
        if (pageLimit <= 0) pageLimit = extracted.PageCount;

        var pages = extracted.Pages.ToDictionary(p => p.PageNumber, p => p.Text);
        var pagesToOcr = Enumerable.Range(1, Math.Min(pageLimit, extracted.PageCount))
            .Where(page => !pages.TryGetValue(page, out var text) || string.IsNullOrWhiteSpace(text))
            .ToArray();
        if (pagesToOcr.Length == 0) return extracted;

        using var ocrDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(_options.OcrTimeoutSeconds));
        try { OcrGate.Wait(ocrDeadline.Token); }
        catch (OperationCanceledException)
        {
            _log.LogWarning("OCR time budget expired while waiting for the local OCR slot; retaining text extracted directly from the PDF.");
            return extracted;
        }

        try
        {
            using var temp = new TemporaryDirectory();
            var pdfPath = Path.Combine(temp.Path, "source.pdf");
            File.WriteAllBytes(pdfPath, pdfBytes);

            foreach (var pageNumber in pagesToOcr)
            {
                try
                {
                    var imagePrefix = Path.Combine(temp.Path, $"page-{pageNumber}");
                    RunProcess(RunProcessAsync(_options.PdfToPpmPath,
                        ["-f", pageNumber.ToString(), "-l", pageNumber.ToString(), "-singlefile", "-scale-to", _options.OcrMaxDimension.ToString(), "-png", pdfPath, imagePrefix],
                        ocrDeadline.Token));

                    var imagePath = imagePrefix + ".png";
                    if (!File.Exists(imagePath))
                    {
                        _log.LogWarning("PDF rasterizer produced no image for page {PageNumber}.", pageNumber);
                        continue;
                    }

                    var ocr = RunProcess(RunProcessAsync(_options.TesseractPath,
                        [imagePath, "stdout", "-l", _options.OcrLanguage, "--psm", "3"],
                        ocrDeadline.Token));
                    var text = PdfSanitizer.Clean(ocr, _options.SanitizeUnicode, _options.RemovePageNumbers);
                    if (!string.IsNullOrWhiteSpace(text)) pages[pageNumber] = text;
                    File.Delete(imagePath);
                }
                catch (Win32Exception ex)
                {
                    _log.LogError(ex, "Local OCR tool is unavailable; retaining text extracted directly from the PDF.");
                    break;
                }
                catch (OperationCanceledException) when (ocrDeadline.IsCancellationRequested)
                {
                    _log.LogWarning("OCR time budget of {TimeoutSeconds} seconds expired; returning text extracted so far.", _options.OcrTimeoutSeconds);
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "OCR failed for PDF page {PageNumber}; continuing with extracted text.", pageNumber);
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not run local OCR; retaining text extracted directly from the PDF.");
            return extracted;
        }
        finally { OcrGate.Release(); }

        var merged = pages.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)).ToList();
        return new PdfContent(extracted.PageCount, merged.Sum(p => p.Value.Length), merged);
    }

    private static string RunProcess(Task<string> process) => process.GetAwaiter().GetResult();

    private static async Task<string> RunProcessAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) throw new InvalidOperationException($"Could not start OCR tool '{executable}'.");

        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try
            {
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(stdout, stderr);
            }
            catch { }
            throw;
        }

        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"OCR tool '{executable}' failed: {Trim(error)}");
        return output;
    }

    private static string Trim(string value) => value.Length <= 500 ? value : value[..500];

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("rag-ocr-").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

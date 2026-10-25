using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;

namespace VnFinanceExtractor.Tests;

public sealed class RealResumePdfTheoryAttribute : TheoryAttribute
{
    public RealResumePdfTheoryAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_RESUME_PDF")))
            Skip = "Cần PDF thật qua VNFINANCE_TEST_RESUME_PDF; không tạo PDF hay số tài chính mẫu.";
    }
}

public class DownloadResumeTests
{
    [RealResumePdfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_Must_Append_Only_On_Valid_206_And_Truncate_When_Server_Returns_200(bool supportsRange)
    {
        byte[] actual = await File.ReadAllBytesAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_RESUME_PDF")!);
        Assert.True(actual.Length > 2048);
        string dir = Path.Combine(Path.GetTempPath(), "real-pdf-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var url = new Uri("https://example.com/AAA.pdf");
            string path = Path.Combine(dir, "AAA.pdf");
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)))[..12];
            string part = path + "." + key + ".part";
            await File.WriteAllBytesAsync(part, actual[..1024]);
            await File.WriteAllTextAsync(part + ".json", JsonSerializer.Serialize(new
            { Url = url.AbsoluteUri, ETag = "\"real-pdf-test\"", LastModified = (DateTimeOffset?)null, Length = actual.LongLength }));
            var handler = new ResumeHandler(actual, supportsRange);
            using var http = new HttpClient(handler);
            var source = new PublicReportPdfSource(http);
            await source.DownloadAsync(new ReportPdf("AAA", new ReportPeriod(2026, 1), url, "BCTC thật", "test transport"), path, default);
            Assert.Equal(1024, handler.RequestedOffset);
            Assert.Equal(actual, await File.ReadAllBytesAsync(path));
            Assert.False(File.Exists(part));
            Assert.False(File.Exists(part + ".json"));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ResumeHandler(byte[] actual, bool supportsRange) : HttpMessageHandler
    {
        public long? RequestedOffset { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestedOffset = request.Headers.Range?.Ranges.Single().From;
            Assert.NotNull(request.Headers.IfRange);
            int offset = supportsRange ? (int)RequestedOffset!.Value : 0;
            var response = new HttpResponseMessage(supportsRange ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            { Content = new ByteArrayContent(actual[offset..]) };
            response.Headers.ETag = new EntityTagHeaderValue("\"real-pdf-test\"");
            if (supportsRange) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, actual.Length - 1, actual.Length);
            return Task.FromResult(response);
        }
    }
}

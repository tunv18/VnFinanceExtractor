using System.Net;
using System.Text;
using VnFinanceExtractor.Infrastructure.Services;

namespace VnFinanceExtractor.Tests;

public class CloudAssistantTests
{
    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.OK, string? modelCatalog = null, string? continuation = null) : HttpMessageHandler
    {
        private int _chatRequests;
        public List<Uri> Addresses { get; } = [];
        public Uri? Address { get; private set; }
        public string? Authorization { get; private set; }
        public string RequestBody { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Address = request.RequestUri; Addresses.Add(request.RequestUri!); Authorization = request.Headers.Authorization?.Scheme;
            RequestBody = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            string responseBody = request.RequestUri!.AbsolutePath.EndsWith("/models") && modelCatalog != null ? modelCatalog
                : _chatRequests++ > 0 && continuation != null ? continuation : body;
            return new(status) { Content = new StringContent(responseBody, Encoding.UTF8) };
        }
    }
    private sealed class Progress(Action<string> collect) : IProgress<string>
    { public void Report(string value) => collect(value); }

    [Fact]
    public async Task Default_Uses_Kilo_Cloud_And_Free_Route_Without_Installing_A_Model()
    {
        var config = new AssistantConfiguration();
        Assert.Equal(AssistantProvider.Kilo, config.Provider);
        Assert.Equal("kilo-auto/free", config.Model);
        Assert.DoesNotContain(Enum.GetNames<AssistantProvider>(), name => name.Contains("Ollama", StringComparison.OrdinalIgnoreCase));
        using var handler = new Handler("data: {\"choices\":[{\"delta\":{\"content\":\"Đã nhận\"}}]}\n\ndata: [DONE]\n");
        using var http = new HttpClient(handler); string answer = "";
        await new AssistantChatClient(http).StreamAsync(config, "test-only-placeholder", "", [new("user", "Hướng dẫn")], new Progress(s => answer += s), default);
        Assert.Equal("ai-gateway.kilo.ai", handler.Address!.Host);
        Assert.Equal("/api/v1/chat/completions", handler.Address.AbsolutePath);
        Assert.Equal("Bearer", handler.Authorization);
        Assert.Contains("Đã nhận", answer);
        Assert.DoesNotContain("test-only-placeholder", handler.RequestBody);
        Assert.DoesNotContain("tools", handler.RequestBody);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434")]
    [InlineData("https://localhost/v1")]
    [InlineData("https://unrelated.example/v1")]
    public async Task Kilo_Rejects_Local_Or_Wrong_Host_Without_Making_A_Request(string endpoint)
    {
        using var handler = new Handler(""); using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => new AssistantChatClient(http).ModelsAsync(new() { BaseUrl = endpoint }, "test-only-placeholder", default));
        Assert.Null(handler.Address);
    }

    [Fact]
    public async Task Free_Mode_Rejects_A_Paid_Model_Without_Making_A_Request()
    {
        using var handler = new Handler(""); using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => new AssistantChatClient(http).StreamAsync(new() { Provider = AssistantProvider.OpenAICompatible, BaseUrl = "https://custom.example/v1", Model = "paid-model", FreeOnly = true }, "test-only-placeholder", "", [], new Progress(_ => { }), default));
        Assert.Null(handler.Address);
    }

    [Fact]
    public async Task Free_Model_List_Requires_Zero_Input_And_Output_Prices()
    {
        using var handler = new Handler("{\"data\":[{\"id\":\"free:free\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0\"}},{\"id\":\"paid-output\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0.1\"}},{\"id\":\"unknown\"}]}");
        using var http = new HttpClient(handler);
        var models = await new AssistantChatClient(http).ModelsAsync(new() { FreeOnly = true }, "test-only-placeholder", default);
        Assert.Equal("free:free", Assert.Single(models).Id);
    }

    [Theory]
    [InlineData("https://custom.example/v1", "https://custom.example/v1")]
    [InlineData("https://custom.example/v1/", "https://custom.example/v1")]
    [InlineData("https://custom.example/prefix/v1/chat/completions", "https://custom.example/prefix/v1")]
    [InlineData("https://custom.example/prefix/v1/models", "https://custom.example/prefix/v1")]
    public void Custom_Base_Or_Full_Endpoint_Preserves_Provider_Path(string input, string expected)
        => Assert.Equal(expected, AssistantChatClient.NormalizeBaseUrl(new() { Provider = AssistantProvider.OpenAICompatible, BaseUrl = input }));

    [Theory]
    [InlineData("https://custom.example/v1?api_key=placeholder")]
    [InlineData("https://custom.example/v1#fragment")]
    [InlineData("https://user:placeholder@custom.example/v1")]
    [InlineData("http://custom.example/v1")]
    public void Custom_Api_Rejects_Credentials_In_Url_And_Insecure_Transport(string endpoint)
        => Assert.Throws<ArgumentException>(() => AssistantChatClient.NormalizeBaseUrl(new() { Provider = AssistantProvider.OpenAICompatible, BaseUrl = endpoint }));

    [Fact]
    public async Task Custom_Model_Still_Uses_Kilo_Gateway_And_Its_Zero_Price_Catalog()
    {
        using var handler = new Handler("data: {\"choices\":[{\"delta\":{\"content\":\"OK\"}}]}\n\ndata: [DONE]\n", modelCatalog:
            "{\"data\":[{\"id\":\"manual-kilo-model\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0\"}}]}");
        using var http = new HttpClient(handler);
        await new AssistantChatClient(http).StreamAsync(new() { Model = "manual-kilo-model", FreeOnly = true }, "test-only-placeholder", "", [new("user", "Hi")], new Progress(_ => { }), default);
        Assert.Equal(2, handler.Addresses.Count);
        Assert.All(handler.Addresses, uri => Assert.Equal("ai-gateway.kilo.ai", uri.Host));
        using var request = System.Text.Json.JsonDocument.Parse(handler.RequestBody);
        Assert.Equal("manual-kilo-model", request.RootElement.GetProperty("model").GetString());
        Assert.Equal("/api/v1/chat/completions", handler.Address!.AbsolutePath);
    }

    [Fact]
    public async Task Kilo_Custom_Model_With_Nonzero_Price_Is_Blocked_Before_Chat_When_FreeOnly()
    {
        using var handler = new Handler("{\"data\":[{\"id\":\"manual-kilo-model\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0.1\"}}]}");
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => new AssistantChatClient(http).StreamAsync(new() { Model = "manual-kilo-model", FreeOnly = true }, "test-only-placeholder", "", [], new Progress(_ => { }), default));
        Assert.EndsWith("/models", Assert.Single(handler.Addresses).AbsolutePath);
    }

    [Fact]
    public async Task Direct_Custom_Api_Uses_Typed_Model_Without_Listing_Models()
    {
        using var handler = new Handler("data: {\"choices\":[{\"delta\":{\"content\":\"OK\"}}]}\n\ndata: [DONE]\n");
        using var http = new HttpClient(handler);
        var config = new AssistantConfiguration { Provider = AssistantProvider.OpenAICompatible, BaseUrl = "https://custom.example/prefix/v1/chat/completions", Model = "my-deployment-id", FreeOnly = false };
        var restored = System.Text.Json.JsonSerializer.Deserialize<AssistantConfiguration>(System.Text.Json.JsonSerializer.Serialize(config))!;
        await new AssistantChatClient(http).StreamAsync(restored, "test-only-placeholder", "", [new("user", "Hi")], new Progress(_ => { }), default);
        Assert.Equal("/prefix/v1/chat/completions", Assert.Single(handler.Addresses).AbsolutePath);
        using var request = System.Text.Json.JsonDocument.Parse(handler.RequestBody);
        Assert.Equal("my-deployment-id", request.RootElement.GetProperty("model").GetString());
        Assert.Equal("Bearer", handler.Authorization);
        Assert.DoesNotContain("test-only-placeholder", handler.RequestBody);
    }

    [Fact]
    public async Task Data_Tool_Only_Opens_Application_Editor_And_Reports_Actual_Result()
    {
        using var handler = new Handler("data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"function\":{\"name\":\"open_financial_data_editor\",\"arguments\":\"{}\"}}]}}]}\n\ndata: [DONE]\n", continuation: "data: {\"choices\":[{\"delta\":{\"content\":\"Chưa lưu thay đổi\"}}]}\n\ndata: [DONE]\n");
        using var http = new HttpClient(handler); int opened = 0; string answer = "";
        await new AssistantChatClient(http).StreamAsync(new(), "test-only-placeholder", "", [new("user", "Bổ sung dữ liệu")], new Progress(s => answer += s), default,
            _ => { opened++; return Task.FromResult("Chưa lưu thay đổi"); });
        Assert.Equal(1, opened); Assert.Contains("Chưa lưu thay đổi", answer);
        Assert.Contains("open_financial_data_editor", handler.RequestBody);
        Assert.DoesNotContain("execute_command", handler.RequestBody);
    }
}

public class AdaptiveUpdatePolicyTests
{
    [Fact]
    public void Complete_Tickers_Wait_For_A_Future_Reporting_Window()
    {
        var now = new DateTime(2026, 10, 25, 14, 0, 0);
        Assert.True(AdaptiveReportPlanner.NextReportingWindow(now) > now);
        Assert.All(AdaptiveReportPlanner.CurrentTargets(now), period =>
            Assert.True(VnFinanceExtractor.Infrastructure.Services.FilingCalendar.GetWindow(period).Opens <= now));
        Assert.False(AdaptiveReportPlanner.HasSourceData(new VnFinanceExtractor.Core.Domain.MarketSummaryItem()));
        Assert.True(AdaptiveReportPlanner.RetryDelay(now, 5, false) >= AdaptiveReportPlanner.RetryDelay(now, 1, false));
    }
}

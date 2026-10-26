using System.Net;
using System.Text;
using System.Text.Json;
using VnFinanceExtractor.Infrastructure.Services;

namespace VnFinanceExtractor.Tests;

public class AssistantResearchAndArchiveTests
{
    private sealed class ImmediateProgress(Action<string> append) : IProgress<string>
    { public void Report(string value) => append(value); }
    private sealed class ToolRoundHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            string body = Requests.Count == 1
                ? "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"lookup-1\",\"function\":{\"name\":\"lookup_financial_data\",\"arguments\":\"{\\\"ticker\\\":\"}}]}}]}\n\n"
                    + "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"VIC\\\"}\"}}]}}]}\n\ndata: [DONE]\n"
                : "data: {\"choices\":[{\"delta\":{\"content\":\"Tra cứu đã hoàn tất; chưa nhận số liệu.\"}}]}\n\ndata: [DONE]\n";
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        }
    }
    private sealed class AnthropicToolHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/v1/messages", request.RequestUri!.AbsolutePath);
            Assert.True(request.Headers.Contains("x-api-key")); Assert.Null(request.Headers.Authorization);
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            string body = Requests.Count == 1
                ? "data: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"search-1\",\"name\":\"search_web\",\"input\":{}}}\n\n"
                    + "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"query\\\":\\\"VIC BCTC\\\"}\"}}\n\n"
                : "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Chưa nhận được nguồn.\"}}\n\n";
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        }
    }
    [Fact]
    public async Task Fragmented_Tool_Arguments_Are_Resolved_And_Returned_To_The_Same_Paid_Model()
    {
        using var handler = new ToolRoundHandler(); using var http = new HttpClient(handler);
        string? requestedTicker = null; string output = "";
        AssistantTool tool = new("lookup_financial_data", "Read source", new { type = "object" }, (args, _) =>
        { requestedTicker = args.GetProperty("ticker").GetString(); return Task.FromResult("[LOOKUP:VIC] Chưa nhận số liệu."); });
        var config = new AssistantConfiguration { Provider = AssistantProvider.OpenAICompatible, BaseUrl = "https://custom.example/v1", Model = "paid-custom-model" };
        Assert.False(config.FreeOnly);
        await new AssistantChatClient(http).StreamAsync(config, "test-only-placeholder", "Ngữ cảnh ban đầu FPT", [new("user", "Phân tích VIC")], new ImmediateProgress(s => output += s), default, researchTools: [tool]);
        Assert.Equal("VIC", requestedTicker); Assert.Equal(2, handler.Requests.Count);
        using var second = JsonDocument.Parse(handler.Requests[1]);
        Assert.Equal("paid-custom-model", second.RootElement.GetProperty("model").GetString());
        Assert.Contains(second.RootElement.GetProperty("messages").EnumerateArray(), m => m.GetProperty("role").GetString() == "tool" && m.GetProperty("tool_call_id").GetString() == "lookup-1" && m.GetProperty("content").GetString()!.Contains("[LOOKUP:VIC]"));
        Assert.Contains("Tra cứu đã hoàn tất", output); Assert.DoesNotContain("test-only-placeholder", handler.Requests[1]);
    }
    [Fact]
    public async Task Anthropic_Research_Returns_A_Tool_Result_Before_The_Final_Answer()
    {
        using var handler = new AnthropicToolHandler(); using var http = new HttpClient(handler); string output = "";
        AssistantTool search = new("search_web", "Search public sources", new { type = "object" }, (args, _) =>
        { Assert.Equal("VIC BCTC", args.GetProperty("query").GetString()); return Task.FromResult("Không có kết quả."); });
        await new AssistantChatClient(http).StreamAsync(new() { Provider = AssistantProvider.Anthropic, BaseUrl = "https://api.anthropic.com/v1", Model = "selected-model" }, "test-only-placeholder", "", [new("user", "Tra nguồn VIC")], new ImmediateProgress(s => output += s), default, researchTools: [search]);
        Assert.Equal(2, handler.Requests.Count);
        using var request = JsonDocument.Parse(handler.Requests[1]);
        var last = request.RootElement.GetProperty("messages").EnumerateArray().Last();
        Assert.Equal("tool_result", last.GetProperty("content")[0].GetProperty("type").GetString());
        Assert.Equal("search-1", last.GetProperty("content")[0].GetProperty("tool_use_id").GetString());
        Assert.Contains("Chưa nhận được nguồn", output);
    }
    [Fact]
    public void Archive_Preserves_Interrupted_Turns_And_Isolated_Scope_Without_Provider_Settings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "assistant-archive-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AssistantConversationStore(directory); string id = Guid.NewGuid().ToString("N");
            var original = new AssistantConversation(id, "Giải thích ROE", "VIC · Hội thoại", "Ngữ cảnh lịch sử", [new("user", "Giải thích ROE"), new("assistant", "Phần trả lời đang nhận")], DateTimeOffset.UtcNow, true);
            store.Save(original); var saved = store.Load(id)!;
            Assert.Equal(original.ScopeTitle, saved.ScopeTitle); Assert.True(saved.Interrupted); Assert.Equal(original.Turns, saved.Turns);
            Assert.Equal(id, Assert.Single(store.List()).Id);
            store.Save(original with { Turns = [.. original.Turns, new("assistant", "Đã hoàn tất")], Interrupted = false });
            Assert.False(store.Load(id)!.Interrupted); Assert.Equal(3, store.Load(id)!.Turns.Count);
            string json = File.ReadAllText(Path.Combine(directory, "conversations", id + ".json"));
            Assert.DoesNotContain("ApiKey", json); Assert.DoesNotContain("BaseUrl", json);
            Assert.Throws<ArgumentException>(() => store.Load("../assistant_settings"));
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(directory, "conversations"), "*.tmp"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}

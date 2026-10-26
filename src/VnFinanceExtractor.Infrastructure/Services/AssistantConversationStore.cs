using System.Text.Json;

namespace VnFinanceExtractor.Infrastructure.Services;

public sealed record AssistantConversation(string Id, string Title, string ScopeTitle, string Context,
    IReadOnlyList<AssistantChatTurn> Turns, DateTimeOffset UpdatedAtUtc, bool Interrupted = false);
public sealed record AssistantConversationInfo(string Id, string Title, string ScopeTitle, DateTimeOffset UpdatedAtUtc, bool Interrupted);

/// <summary>Local conversation snapshots only. Provider configuration and credentials never enter this archive.</summary>
public sealed class AssistantConversationStore(string directory)
{
    private static readonly object Gate = new();
    private string Folder => Path.Combine(directory, "conversations");
    private string FilePath(string id) => Guid.TryParseExact(id, "N", out _) ? Path.Combine(Folder, id + ".json")
        : throw new ArgumentException("Mã hội thoại không hợp lệ.", nameof(id));
    public void Save(AssistantConversation conversation)
    {
        lock (Gate)
        {
            string path = FilePath(conversation.Id); Directory.CreateDirectory(Folder);
            string json = JsonSerializer.Serialize(conversation);
            if (json.Length > 4_000_000) throw new IOException("Hội thoại vượt giới hạn lưu 4 MB; xuất hội thoại và tạo phiên mới.");
            File.WriteAllText(path + ".tmp", json); File.Move(path + ".tmp", path, true);
            string metadata = path + ".meta";
            File.WriteAllText(metadata + ".tmp", JsonSerializer.Serialize(new AssistantConversationInfo(conversation.Id, conversation.Title, conversation.ScopeTitle, conversation.UpdatedAtUtc, conversation.Interrupted)));
            File.Move(metadata + ".tmp", metadata, true);
        }
    }
    public AssistantConversation? Load(string id)
    {
        lock (Gate)
        {
            string path = FilePath(id);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 16_000_000) throw new IOException("Tệp hội thoại quá lớn.");
            var saved = JsonSerializer.Deserialize<AssistantConversation>(File.ReadAllText(path));
            if (saved == null || saved.Id != id || saved.Turns == null || saved.ScopeTitle == null || saved.Context == null || saved.Turns.Any(t => t == null || t.Content == null || t.Role is not ("user" or "assistant")))
                throw new InvalidDataException("Tệp hội thoại không hợp lệ.");
            return saved;
        }
    }
    public IReadOnlyList<AssistantConversationInfo> List()
    {
        if (!Directory.Exists(Folder)) return [];
        var output = new List<AssistantConversationInfo>();
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(200))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _)) continue;
            try
            {
                lock (Gate)
                {
                    string id = Path.GetFileNameWithoutExtension(file.Name), metadata = file.FullName + ".meta";
                    if (File.Exists(metadata) && new FileInfo(metadata).Length < 32000
                        && JsonSerializer.Deserialize<AssistantConversationInfo>(File.ReadAllText(metadata)) is { } info && info.Id == id)
                        output.Add(info);
                    else if (Load(id) is { } item) output.Add(new(item.Id, item.Title, item.ScopeTitle, item.UpdatedAtUtc, item.Interrupted));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
        return output.OrderByDescending(c => c.UpdatedAtUtc).ToArray();
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VnFinanceExtractor.Desktop;

/// <summary>API keys are protected for the current Windows user, separate from portable model settings.</summary>
internal sealed class AssistantCredentialStore(string directory)
{
    private string FilePath => Path.Combine(directory, "assistant_credentials.dpapi.json");
    public string Read(string endpoint)
    {
        if (!File.Exists(FilePath)) return "";
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? [];
        if (!entries.TryGetValue(endpoint.TrimEnd('/'), out string? encrypted)) return "";
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser));
    }
    public void Save(string endpoint, string key)
    {
        Directory.CreateDirectory(directory);
        var entries = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? [] : new();
        if (key.Length == 0) entries.Remove(endpoint.TrimEnd('/'));
        else entries[endpoint.TrimEnd('/')] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        string temp = FilePath + ".tmp"; File.WriteAllText(temp, JsonSerializer.Serialize(entries)); File.Move(temp, FilePath, true);
    }
}

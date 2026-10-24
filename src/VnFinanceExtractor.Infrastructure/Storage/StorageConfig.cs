using System.Text.Json;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Cấu hình quản lý tập trung toàn bộ cấu trúc thư mục lưu trữ của hệ thống:
/// - Nơi lưu trữ tài liệu tải về (Raw Downloads / PDF inbox): data/downloads/
/// - Nơi lưu trữ dữ liệu bóc tách (Extracted Data): data/extracted/ (SQLite DB & Exports CSV/JSON)
/// Hỗ trợ cấu hình qua file storage_settings.json, biến môi trường hoặc tham số code.
/// </summary>
public class StorageConfig
{
    private static StorageConfig? _defaultInstance;
    private static readonly object _lock = new();

    public static StorageConfig Default
    {
        get
        {
            if (_defaultInstance == null)
            {
                lock (_lock)
                {
                    _defaultInstance ??= InitializeDefault();
                }
            }
            return _defaultInstance;
        }
        set
        {
            lock (_lock)
            {
                _defaultInstance = value;
            }
        }
    }

    public string BaseDirectory { get; set; } = string.Empty;
    public string DownloadsDirectory { get; set; } = string.Empty;
    public string DownloadsAnnualDirectory { get; set; } = string.Empty;
    public string DownloadsQuarterlyDirectory { get; set; } = string.Empty;

    public string ExtractedDirectory { get; set; } = string.Empty;
    public string ExtractedAnnualDirectory { get; set; } = string.Empty;
    public string ExtractedQuarterlyDirectory { get; set; } = string.Empty;

    public string DatabasePath { get; set; } = string.Empty;
    public string ExportsDirectory { get; set; } = string.Empty;

    public StorageConfig() : this(null)
    {
    }

    public StorageConfig(string? customBaseDirectory)
    {
        string baseDir;
        if (!string.IsNullOrWhiteSpace(customBaseDirectory))
        {
            baseDir = Path.GetFullPath(customBaseDirectory);
        }
        else
        {
            string? envDataDir = Environment.GetEnvironmentVariable("VNFINANCE_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(envDataDir))
            {
                baseDir = Path.GetFullPath(envDataDir);
            }
            else
            {
                string projectRoot = FindProjectRoot();
                baseDir = Path.Combine(projectRoot, "data");
            }
        }

        BaseDirectory = Path.GetFullPath(baseDir);

        string? envDownloads = Environment.GetEnvironmentVariable("VNFINANCE_DOWNLOADS_DIR");
        DownloadsDirectory = Path.GetFullPath(!string.IsNullOrWhiteSpace(envDownloads)
            ? envDownloads
            : Path.Combine(BaseDirectory, "downloads"));

        DownloadsAnnualDirectory = Path.GetFullPath(Path.Combine(DownloadsDirectory, "bctc_nam"));
        DownloadsQuarterlyDirectory = Path.GetFullPath(Path.Combine(DownloadsDirectory, "bctc_quy"));

        string? envExtracted = Environment.GetEnvironmentVariable("VNFINANCE_EXTRACTED_DIR");
        ExtractedDirectory = Path.GetFullPath(!string.IsNullOrWhiteSpace(envExtracted)
            ? envExtracted
            : Path.Combine(BaseDirectory, "extracted"));

        ExtractedAnnualDirectory = Path.GetFullPath(Path.Combine(ExtractedDirectory, "bctc_nam"));
        ExtractedQuarterlyDirectory = Path.GetFullPath(Path.Combine(ExtractedDirectory, "bctc_quy"));

        DatabasePath = Path.GetFullPath(Path.Combine(ExtractedDirectory, "vnfinance_data.db"));
        ExportsDirectory = ExtractedAnnualDirectory;
    }

    public string GetDownloadsDirectory(bool isQuarterly) =>
        isQuarterly ? DownloadsQuarterlyDirectory : DownloadsAnnualDirectory;

    public string GetExtractedDirectory(bool isQuarterly) =>
        isQuarterly ? ExtractedQuarterlyDirectory : ExtractedAnnualDirectory;

    public void EnsureDirectoriesCreated()
    {
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(DownloadsDirectory);
        Directory.CreateDirectory(DownloadsAnnualDirectory);
        Directory.CreateDirectory(DownloadsQuarterlyDirectory);

        Directory.CreateDirectory(ExtractedDirectory);
        Directory.CreateDirectory(ExtractedAnnualDirectory);
        Directory.CreateDirectory(ExtractedQuarterlyDirectory);

        MigrateLegacyFilesIfNecessary();
    }

    private void MigrateLegacyFilesIfNecessary()
    {
        try
        {
            string projectRoot = FindProjectRoot();

            // Di chuyển DB cũ ở thư mục gốc vào data/extracted/ nếu chưa có
            string legacyDb = Path.Combine(projectRoot, "vnfinance_data.db");
            if (File.Exists(legacyDb) && !File.Exists(DatabasePath))
            {
                File.Copy(legacyDb, DatabasePath, overwrite: false);
            }

            // Tự động phân loại tài liệu PDF ở thư mục downloads gốc vào bctc_nam hoặc bctc_quy
            if (Directory.Exists(DownloadsDirectory))
            {
                var rootPdfs = Directory.GetFiles(DownloadsDirectory, "*.pdf", SearchOption.TopDirectoryOnly);
                foreach (var pdf in rootPdfs)
                {
                    string fn = Path.GetFileName(pdf).ToUpperInvariant();
                    bool isQuarterly = System.Text.RegularExpressions.Regex.IsMatch(fn, @"Q(?:UY)?[\s._-]*[1-4]|\bQUY\b|\bQ[1-4]\b");
                    string destDir = isQuarterly ? DownloadsQuarterlyDirectory : DownloadsAnnualDirectory;
                    Directory.CreateDirectory(destDir);
                    string destFile = Path.Combine(destDir, Path.GetFileName(pdf));
                    if (!File.Exists(destFile))
                    {
                        File.Move(pdf, destFile);
                    }
                    else
                    {
                        File.Delete(pdf);
                    }
                }
            }

            // Tự động chuyển các file từ thư mục exports cũ về bctc_nam hoặc bctc_quy và xóa folder exports
            string legacyExportsDir = Path.Combine(ExtractedDirectory, "exports");
            if (Directory.Exists(legacyExportsDir))
            {
                var exportFiles = Directory.GetFiles(legacyExportsDir, "*.*");
                foreach (var file in exportFiles)
                {
                    string fn = Path.GetFileName(file).ToUpperInvariant();
                    bool isQuarterly = System.Text.RegularExpressions.Regex.IsMatch(fn, @"Q(?:UY)?[\s._-]*[1-4]|\bQUY\b|\bQ[1-4]\b");
                    string destDir = isQuarterly ? ExtractedQuarterlyDirectory : ExtractedAnnualDirectory;
                    Directory.CreateDirectory(destDir);
                    string destFile = Path.Combine(destDir, Path.GetFileName(file));
                    if (!File.Exists(destFile))
                    {
                        File.Move(file, destFile);
                    }
                    else
                    {
                        File.Delete(file);
                    }
                }
                try { Directory.Delete(legacyExportsDir, recursive: true); } catch { }
            }
        }
        catch
        {
            // Bỏ qua lỗi di chuyển nếu file đang bị lock
        }
    }

    public static string FindProjectRoot()
    {
        // 1. Quét ngược lên từ Current Directory
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VnFinanceExtractor.sln")) ||
                Directory.Exists(Path.Combine(dir.FullName, "src", "VnFinanceExtractor.Core")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        // 2. Quét ngược lên từ BaseDirectory của AppDomain
        dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VnFinanceExtractor.sln")) ||
                Directory.Exists(Path.Combine(dir.FullName, "src", "VnFinanceExtractor.Core")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    private static StorageConfig InitializeDefault()
    {
        string root = FindProjectRoot();
        string settingsPath = Path.Combine(root, "storage_settings.json");
        if (File.Exists(settingsPath))
        {
            try
            {
                var loaded = LoadFromFile(settingsPath);
                if (loaded != null)
                {
                    loaded.EnsureDirectoriesCreated();
                    return loaded;
                }
            }
            catch
            {
                // Fallback nếu JSON lỗi
            }
        }

        var config = new StorageConfig();
        config.EnsureDirectoriesCreated();
        return config;
    }

    public static StorageConfig? LoadFromFile(string filePath)
    {
        if (!File.Exists(filePath)) return null;

        string json = File.ReadAllText(filePath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        JsonElement storageElement = root;
        if (root.TryGetProperty("Storage", out var elem))
        {
            storageElement = elem;
        }

        string projectRoot = FindProjectRoot();

        string? baseDir = storageElement.TryGetProperty("BaseDirectory", out var b) ? b.GetString() : null;
        string? dlDir = storageElement.TryGetProperty("DownloadsDirectory", out var d) ? d.GetString() : null;
        string? extDir = storageElement.TryGetProperty("ExtractedDirectory", out var e) ? e.GetString() : null;
        string? dbPath = storageElement.TryGetProperty("DatabasePath", out var db) ? db.GetString() : null;
        string? expDir = storageElement.TryGetProperty("ExportsDirectory", out var exp) ? exp.GetString() : null;

        string resolvedBase = Path.GetFullPath(!string.IsNullOrWhiteSpace(baseDir)
            ? (Path.IsPathRooted(baseDir) ? baseDir : Path.Combine(projectRoot, baseDir))
            : Path.Combine(projectRoot, "data"));

        var config = new StorageConfig(resolvedBase);

        if (!string.IsNullOrWhiteSpace(dlDir))
            config.DownloadsDirectory = Path.GetFullPath(Path.IsPathRooted(dlDir) ? dlDir : Path.Combine(projectRoot, dlDir));

        if (!string.IsNullOrWhiteSpace(extDir))
            config.ExtractedDirectory = Path.GetFullPath(Path.IsPathRooted(extDir) ? extDir : Path.Combine(projectRoot, extDir));

        if (!string.IsNullOrWhiteSpace(dbPath))
            config.DatabasePath = Path.GetFullPath(Path.IsPathRooted(dbPath) ? dbPath : Path.Combine(projectRoot, dbPath));

        if (!string.IsNullOrWhiteSpace(expDir))
            config.ExportsDirectory = Path.GetFullPath(Path.IsPathRooted(expDir) ? expDir : Path.Combine(projectRoot, expDir));

        return config;
    }

    /// <summary>
    /// Thay đổi cấu hình ổ lưu trữ tập trung, tự động khởi tạo thư mục và lưu vào settings file
    /// </summary>
    public static StorageConfig UpdateDefaultStorage(string? customBaseDirectory, string? customDownloads = null, string? customExtracted = null, bool persistToFile = true)
    {
        lock (_lock)
        {
            var config = new StorageConfig(customBaseDirectory);
            if (!string.IsNullOrWhiteSpace(customDownloads))
            {
                config.DownloadsDirectory = Path.GetFullPath(customDownloads);
            }
            if (!string.IsNullOrWhiteSpace(customExtracted))
            {
                config.ExtractedDirectory = Path.GetFullPath(customExtracted);
                config.DatabasePath = Path.GetFullPath(Path.Combine(config.ExtractedDirectory, "vnfinance_data.db"));
                config.ExportsDirectory = Path.GetFullPath(Path.Combine(config.ExtractedDirectory, "exports"));
            }
            config.EnsureDirectoriesCreated();
            _defaultInstance = config;

            if (persistToFile)
            {
                string settingsPath = Path.Combine(FindProjectRoot(), "storage_settings.json");
                config.SaveToFile(settingsPath);
            }

            return config;
        }
    }

    public void SaveToFile(string filePath)
    {
        var model = new
        {
            Storage = new
            {
                BaseDirectory,
                DownloadsDirectory,
                DownloadsAnnualDirectory,
                DownloadsQuarterlyDirectory,
                ExtractedDirectory,
                ExtractedAnnualDirectory,
                ExtractedQuarterlyDirectory,
                DatabasePath,
                ExportsDirectory
            }
        };

        string json = JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json);
    }
}

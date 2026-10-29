using System.Text.Json;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Cấu hình quản lý tập trung toàn bộ cấu trúc thư mục lưu trữ của hệ thống:
/// - Nơi lưu trữ tài liệu tải về (Raw Downloads / PDF inbox): data/downloads/
/// - Nơi lưu trữ dữ liệu bóc tách (Extracted Data): data/extracted/ (SQLite DB & Exports CSV/JSON)
/// Hỗ trợ cấu hình qua file storage_settings.bin, storage_settings.json, biến môi trường hoặc tham số code.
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

    /// <summary>true khi người dùng tự chỉ định thư mục dữ liệu qua storage_settings.json.</summary>
    public bool IsCustomBaseDirectory { get; set; }

    public string DownloadsDirectory { get; set; } = string.Empty;
    public string DownloadsAnnualDirectory { get; set; } = string.Empty;
    public string DownloadsQuarterlyDirectory { get; set; } = string.Empty;

    public string ExtractedDirectory { get; set; } = string.Empty;
    public string ExtractedAnnualDirectory { get; set; } = string.Empty;
    public string ExtractedQuarterlyDirectory { get; set; } = string.Empty;

    public string DatabasePath { get; set; } = string.Empty;
    public string ExportsDirectory { get; set; } = string.Empty;
    public string LogsDirectory { get; set; } = string.Empty;
    public string DesktopExportDirectory { get; set; } = OperatingSystem.IsWindows()
        && !string.IsNullOrWhiteSpace(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VnFinance") : "";

    /// <summary>Danh sách mã chuẩn của phần mềm (mặc định: symbols_whatlists.bin / symbols_whatlists.txt ở thư mục chương trình).</summary>
    public string? CustomWatchlistPath { get; set; }
    public string WatchlistPath { get; set; } = string.Empty;
    public string WatchlistBinPath { get; set; } = string.Empty;

    /// <summary>Danh mục dự phòng, chỉ dùng khi symbols_whatlists.txt không tồn tại.</summary>
    public string StockListPath { get; set; } = string.Empty;
    public string StockListBinPath { get; set; } = string.Empty;

    /// <summary>Metadata tên doanh nghiệp / sàn / ngành (chỉ phục vụ hiển thị).</summary>
    public string SymbolMetaPath { get; set; } = string.Empty;
    public string SymbolMetaBinPath { get; set; } = string.Empty;

    /// <summary>Phạm vi danh mục đang kích hoạt ("watchlist", "all", "hose", "hnx", "upcom", "custom").</summary>
    public string ActiveScope { get; set; } = "watchlist";

    public StorageConfig() : this(null)
    {
    }

    public StorageConfig(string? customBaseDirectory)
    {
        string baseDir;
        string? envDataDir = Environment.GetEnvironmentVariable("VNFINANCE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(customBaseDirectory))
        {
            baseDir = Path.GetFullPath(customBaseDirectory);
            IsCustomBaseDirectory = true;
        }
        else if (!string.IsNullOrWhiteSpace(envDataDir))
        {
            baseDir = Path.GetFullPath(envDataDir);
            IsCustomBaseDirectory = true;
        }
        else
        {
            // Dữ liệu cục bộ luôn nằm cạnh chương trình (data/ bên cạnh file .exe),
            // nhờ vậy mở thư mục dữ liệu là thấy ngay ở thư mục cài đặt/phát hành.
            string appDir = AppContext.BaseDirectory;
            baseDir = Path.Combine(string.IsNullOrWhiteSpace(appDir) ? FindProjectRoot() : appDir, "data");
        }

        BaseDirectory = Path.GetFullPath(baseDir);

        string? envDownloads = Environment.GetEnvironmentVariable("VNFINANCE_DOWNLOADS_DIR");
        DownloadsDirectory = Path.GetFullPath(!string.IsNullOrWhiteSpace(envDownloads)
            ? envDownloads
            : Path.Combine(BaseDirectory, "download"));

        DownloadsAnnualDirectory = Path.GetFullPath(Path.Combine(DownloadsDirectory, "bctc_nam"));
        DownloadsQuarterlyDirectory = Path.GetFullPath(Path.Combine(DownloadsDirectory, "bctc_quy"));

        string? envExtracted = Environment.GetEnvironmentVariable("VNFINANCE_EXTRACTED_DIR");
        ExtractedDirectory = Path.GetFullPath(!string.IsNullOrWhiteSpace(envExtracted)
            ? envExtracted
            : Path.Combine(BaseDirectory, "extracted"));

        ExtractedAnnualDirectory = Path.GetFullPath(Path.Combine(ExtractedDirectory, "BCTC_Theo_Nam"));
        ExtractedQuarterlyDirectory = Path.GetFullPath(Path.Combine(ExtractedDirectory, "BCTC_Theo_Quy"));

        DatabasePath = Path.GetFullPath(Path.Combine(ExtractedDirectory, "vnfinance_data.db"));
        ExportsDirectory = ExtractedAnnualDirectory;
        LogsDirectory = Path.GetFullPath(Path.Combine(ExtractedDirectory, "logs"));

        string symbolRoot = ResolveSymbolRoot(baseDir);
        WatchlistPath = Path.Combine(symbolRoot, SymbolUniverse.PrimaryFileName);
        WatchlistBinPath = Path.Combine(symbolRoot, SymbolUniverse.PrimaryBinFileName);
        StockListPath = Path.Combine(symbolRoot, SymbolUniverse.FallbackFileName);
        StockListBinPath = Path.Combine(symbolRoot, SymbolUniverse.FallbackBinFileName);
        SymbolMetaPath = Path.Combine(symbolRoot, SymbolUniverse.MetaFileName);
        SymbolMetaBinPath = Path.Combine(symbolRoot, SymbolUniverse.MetaBinFileName);
    }

    /// <summary>
    /// Thư mục chứa các file symbols_*.bin hoặc symbols_*.txt. Khi publish ra thư mục phát hành, ưu tiên file nằm
    /// cạnh file thực thi để người dùng có thể sửa danh sách mã bất cứ lúc nào.
    /// </summary>
    private static string ResolveSymbolRoot(string baseDir)
    {
        string appDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(appDir, SymbolUniverse.PrimaryBinFileName)) ||
            File.Exists(Path.Combine(appDir, SymbolUniverse.PrimaryFileName)) ||
            File.Exists(Path.Combine(appDir, SymbolUniverse.FallbackBinFileName)) ||
            File.Exists(Path.Combine(appDir, SymbolUniverse.FallbackFileName)))
        {
            return appDir;
        }

        string projectRoot = FindProjectRoot();
        if (File.Exists(Path.Combine(projectRoot, SymbolUniverse.PrimaryBinFileName)) ||
            File.Exists(Path.Combine(projectRoot, SymbolUniverse.PrimaryFileName)) ||
            File.Exists(Path.Combine(projectRoot, SymbolUniverse.FallbackBinFileName)) ||
            File.Exists(Path.Combine(projectRoot, SymbolUniverse.FallbackFileName)))
        {
            return projectRoot;
        }

        return baseDir;
    }

    public string GetDownloadsDirectory(bool isQuarterly) =>
        isQuarterly ? DownloadsQuarterlyDirectory : DownloadsAnnualDirectory;

    public string GetExtractedDirectory(bool isQuarterly) =>
        isQuarterly ? ExtractedQuarterlyDirectory : ExtractedAnnualDirectory;

    private static string NormalizeTicker(string ticker)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$"))
            throw new ArgumentException("Mã cổ phiếu không hợp lệ.", nameof(ticker));
        return ticker;
    }

    public string GetTickerDownloadsDirectory(string ticker, bool quarterly)
        => Path.Combine(GetDownloadsDirectory(quarterly), NormalizeTicker(ticker));

    public string GetTickerExportsDirectory(string ticker, bool quarterly)
        => Path.Combine(GetExtractedDirectory(quarterly), NormalizeTicker(ticker));

    // Canonical all-period workbook used by both source-table export and Desktop open/export actions.
    public string GetTickerAllPeriodsWorkbookPath(string ticker)
        => Path.Combine(ExtractedDirectory, "BCTC_ToanBoKy", $"{NormalizeTicker(ticker)}_BCTC_ToanBoKy.xlsx");

    public IEnumerable<string> EnumeratePdfFiles()
    {
        var roots = new List<string> { DownloadsDirectory, Path.Combine(BaseDirectory, "downloads") };
        if (Directory.Exists(BaseDirectory))
            roots.AddRange(Directory.EnumerateDirectories(BaseDirectory)
                .Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), "^[A-Z0-9]{2,10}$"))
                .Select(d => Path.Combine(d, "pdf")));
        return roots.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Distinct();
    }

    private void RefreshLayout()
    {
        DownloadsAnnualDirectory = Path.Combine(DownloadsDirectory, "bctc_nam");
        DownloadsQuarterlyDirectory = Path.Combine(DownloadsDirectory, "bctc_quy");
        ExtractedAnnualDirectory = Path.Combine(ExtractedDirectory, "BCTC_Theo_Nam");
        ExtractedQuarterlyDirectory = Path.Combine(ExtractedDirectory, "BCTC_Theo_Quy");
    }

    public void EnsureDirectoriesCreated()
    {
        RefreshLayout();
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(DownloadsDirectory);
        Directory.CreateDirectory(DownloadsAnnualDirectory);
        Directory.CreateDirectory(DownloadsQuarterlyDirectory);

        Directory.CreateDirectory(ExtractedDirectory);
        Directory.CreateDirectory(ExtractedAnnualDirectory);
        Directory.CreateDirectory(ExtractedQuarterlyDirectory);
        try { string oldNam = Path.Combine(ExtractedDirectory, "bctc_nam"); string oldQuy = Path.Combine(ExtractedDirectory, "bctc_quy"); if (Directory.Exists(oldNam)) Directory.Delete(oldNam, true); if (Directory.Exists(oldQuy)) Directory.Delete(oldQuy, true); } catch { }

        // These folders may be active in current settings. Never delete them as legacy cleanup.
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

            // Legacy PDFs and exports remain in place; readers include the old download tree.

        }
        catch
        {
            // Bỏ qua lỗi di chuyển nếu file đang bị lock
        }
    }

    /// <summary>
    /// Dọn các thư mục "ma" do phiên bản cũ từng tạo ra (data/downloads, data/extracted, data/exports)
    /// khi người dùng đã cấu hình thư mục dữ liệu riêng. Chỉ xóa thư mục rỗng để không mất dữ liệu.
    /// </summary>
    private void CleanupLegacyEmptyDirectories()
    {
        try
        {
            string projectRoot = FindProjectRoot();
            var candidates = new[]
            {
                Path.Combine(projectRoot, "data", "downloads"),
                Path.Combine(projectRoot, "data", "extracted"),
                Path.Combine(projectRoot, "data", "exports")
            };

            foreach (var dir in candidates)
            {
                if (!Directory.Exists(dir)) continue;

                bool sameAsActive =
                    string.Equals(Path.GetFullPath(dir), Path.GetFullPath(DownloadsDirectory), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFullPath(dir), Path.GetFullPath(ExtractedDirectory), StringComparison.OrdinalIgnoreCase);
                if (sameAsActive) continue;

                // Chỉ xóa nếu thư mục hoàn toàn rỗng
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir, recursive: false);
                }
            }
        }
        catch
        {
            // Bỏ qua: chỉ dọn thư mục rỗng, không ảnh hưởng dữ liệu.
        }
    }

    /// <summary>
    /// Thư mục gốc của chương trình. Ưu tiên quét ngược từ thư mục chứa file thực thi
    /// (để chạy từ thư mục khác không bị trỏ nhầm sang cây mã nguồn), sau đó mới tới Current Directory.
    /// </summary>
    public static string FindProjectRoot()
    {
        static string? Walk(string? start)
        {
            var dir = string.IsNullOrWhiteSpace(start) ? null : new DirectoryInfo(start);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "VnFinanceExtractor.sln")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "src", "VnFinanceExtractor.Core")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        return Walk(AppContext.BaseDirectory)
            ?? Walk(Directory.GetCurrentDirectory())
            ?? AppContext.BaseDirectory;
    }

    private static StorageConfig InitializeDefault()
    {
        string root = FindProjectRoot();
        string settingsBinPath = Path.Combine(root, "storage_settings.bin");
        string settingsPath = Path.Combine(root, "storage_settings.json");

        if (File.Exists(settingsBinPath))
        {
            try
            {
                var loaded = LoadFromFile(settingsBinPath);
                if (loaded != null)
                {
                    loaded.EnsureDirectoriesCreated();
                    if (loaded.IsCustomBaseDirectory) loaded.CleanupLegacyEmptyDirectories();
                    return loaded;
                }
            }
            catch
            {
                // Fallback nạp JSON
            }
        }

        if (File.Exists(settingsPath))
        {
            try
            {
                var loaded = LoadFromFile(settingsPath);
                if (loaded != null)
                {
                    loaded.EnsureDirectoriesCreated();
                    if (loaded.IsCustomBaseDirectory) loaded.CleanupLegacyEmptyDirectories();
                    try { loaded.SaveToFile(settingsBinPath); } catch { }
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

        string json;
        if (filePath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length > 9 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4)) == BinaryStorage.MagicPayload)
            {
                int len = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(5, 4));
                json = System.Text.Encoding.UTF8.GetString(bytes, 9, len);
            }
            else
            {
                json = System.Text.Encoding.UTF8.GetString(bytes);
            }
        }
        else
        {
            json = File.ReadAllText(filePath);
        }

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
        string? desktopDir = storageElement.TryGetProperty("DesktopExportDirectory", out var desk) ? desk.GetString() : null;
        string? expDir = storageElement.TryGetProperty("ExportsDirectory", out var exp) ? exp.GetString() : null;

        string resolvedBase = Path.GetFullPath(!string.IsNullOrWhiteSpace(baseDir)
            ? (Path.IsPathRooted(baseDir) ? baseDir : Path.Combine(projectRoot, baseDir))
            : Path.Combine(AppContext.BaseDirectory, "data"));

        var config = new StorageConfig(resolvedBase)
        {
            IsCustomBaseDirectory = !string.IsNullOrWhiteSpace(baseDir)
        };
        if (desktopDir != null) config.DesktopExportDirectory = string.IsNullOrWhiteSpace(desktopDir) ? "" : Path.GetFullPath(desktopDir);

        if (!string.IsNullOrWhiteSpace(dlDir))
            config.DownloadsDirectory = Path.GetFullPath(Path.IsPathRooted(dlDir) ? dlDir : Path.Combine(projectRoot, dlDir));

        if (!string.IsNullOrWhiteSpace(extDir))
            config.ExtractedDirectory = Path.GetFullPath(Path.IsPathRooted(extDir) ? extDir : Path.Combine(projectRoot, extDir));

        if (!string.IsNullOrWhiteSpace(dbPath))
            config.DatabasePath = Path.GetFullPath(Path.IsPathRooted(dbPath) ? dbPath : Path.Combine(projectRoot, dbPath));

        if (!string.IsNullOrWhiteSpace(expDir))
            config.ExportsDirectory = Path.GetFullPath(Path.IsPathRooted(expDir) ? expDir : Path.Combine(projectRoot, expDir));
        if (storageElement.TryGetProperty("ActiveScope", out var sc) && !string.IsNullOrWhiteSpace(sc.GetString()))
            config.ActiveScope = sc.GetString()!;

        config.RefreshLayout();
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
                string settingsBinPath = Path.Combine(FindProjectRoot(), "storage_settings.bin");
                config.SaveToFile(settingsPath);
                try { config.SaveToFile(settingsBinPath); } catch { }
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
                ExportsDirectory,
                LogsDirectory,
                ActiveScope
            }
        };

        if (filePath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(model, new JsonSerializerOptions { WriteIndented = false });
            BinaryStorage.WritePayloadBinaryAsync(filePath, bytes).GetAwaiter().GetResult();
        }
        else
        {
            string json = JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(filePath, json);
        }
    }
}

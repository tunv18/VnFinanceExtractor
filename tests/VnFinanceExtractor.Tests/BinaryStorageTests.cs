using System.Diagnostics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public class BinaryStorageTests
{
    [Fact]
    public void TickersBinary_Write_And_Read_Must_Match_Original_Exactly()
    {
        string dir = Path.Combine(Path.GetTempPath(), "test-bin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string binPath = Path.Combine(dir, "symbols_whatlists.bin");
            var original = new List<string> { "FPT", "VNM", "HPG", "TCB", "VCB", "MBB", "ACB", "MWG", "DGC", "MSN" };

            BinaryStorage.WriteTickersBinary(binPath, original);

            Assert.True(File.Exists(binPath));
            Assert.True(BinaryStorage.TryReadTickersBinary(binPath, out var read));
            Assert.Equal(original, read);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MetaBinary_Write_And_Read_Must_Match_Original_Exactly()
    {
        string dir = Path.Combine(Path.GetTempPath(), "test-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string binPath = Path.Combine(dir, "symbols_meta.bin");
            var names = new Dictionary<string, string>
            {
                ["FPT"] = "CTCP FPT",
                ["VCB"] = "NHTMCP Ngoai Thuong Viet Nam",
                ["SSI"] = "CTCP Chung khoan SSI"
            };
            var exchanges = new Dictionary<string, string>
            {
                ["FPT"] = "HOSE",
                ["VCB"] = "HOSE",
                ["SSI"] = "HOSE"
            };
            var industries = new Dictionary<string, IndustryType>
            {
                ["FPT"] = IndustryType.NonFinancial,
                ["VCB"] = IndustryType.Bank,
                ["SSI"] = IndustryType.Securities
            };

            BinaryStorage.WriteMetaBinary(binPath, names, exchanges, industries);

            Assert.True(File.Exists(binPath));
            Assert.True(BinaryStorage.TryReadMetaBinary(binPath, out var rNames, out var rExchanges, out var rIndustries));
            Assert.Equal("CTCP FPT", rNames["FPT"]);
            Assert.Equal("HOSE", rExchanges["VCB"]);
            Assert.Equal(IndustryType.Securities, rIndustries["SSI"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task AcquisitionItemsBinary_Write_And_Read_Must_Preserve_All_Fields()
    {
        string dir = Path.Combine(Path.GetTempPath(), "test-acq-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string binPath = Path.Combine(dir, "last_report_acquisition.bin");
            var items = new List<ReportAcquisitionItem>
            {
                new("FPT", 2025, 4, "Q4/2025", "Đã có đủ ba bảng nguồn", "CafeF", "Bảng đầy đủ", DateTime.UtcNow),
                new("HPG", 2025, 3, "Q3/2025", "Chờ lấy bảng dữ liệu", "VNDIRECT", "Đang thử lại", DateTime.UtcNow)
            };

            await BinaryStorage.SaveAcquisitionItemsBinaryAsync(binPath, items);

            Assert.True(File.Exists(binPath));
            var read = await BinaryStorage.LoadAcquisitionItemsBinaryAsync(binPath);
            Assert.NotNull(read);
            Assert.Equal(2, read.Count);
            Assert.Equal("FPT", read[0].Ticker);
            Assert.Equal(2025, read[0].Year);
            Assert.Equal(4, read[0].Quarter);
            Assert.Equal("Q4/2025", read[0].Period);
            Assert.Equal("Đã có đủ ba bảng nguồn", read[0].Status);
            Assert.Equal("HPG", read[1].Ticker);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Corrupted_Binary_File_Must_Fail_Gracefully()
    {
        string dir = Path.Combine(Path.GetTempPath(), "test-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string binPath = Path.Combine(dir, "corrupt.bin");
            File.WriteAllBytes(binPath, new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 });

            Assert.False(BinaryStorage.TryReadTickersBinary(binPath, out var tickers));
            Assert.Empty(tickers);

            Assert.False(BinaryStorage.TryReadMetaBinary(binPath, out var names, out var ex, out var ind));
            Assert.Empty(names);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SymbolUniverse_Must_Prioritize_Fresh_Bin_File()
    {
        string dir = Path.Combine(Path.GetTempPath(), "test-universe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string txtPath = Path.Combine(dir, "symbols_whatlists.txt");
            string binPath = Path.Combine(dir, "symbols_whatlists.bin");

            File.WriteAllLines(txtPath, new[] { "OLD1", "OLD2" });
            Thread.Sleep(50); // Đảm bảo timestamp khác biệt

            BinaryStorage.WriteTickersBinary(binPath, new[] { "NEW1", "NEW2", "NEW3" });

            var config = new StorageConfig(dir)
            {
                CustomWatchlistPath = txtPath
            };

            var universe = SymbolUniverse.Load(config);
            Assert.Equal(3, universe.Tickers.Count);
            Assert.Contains("NEW1", universe.Tickers);
            Assert.Contains("NEW2", universe.Tickers);
            Assert.Contains("NEW3", universe.Tickers);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Generate_And_Verify_Project_Binary_Files()
    {
        string root = StorageConfig.FindProjectRoot();
        string winDir = Path.Combine(root, "VnFinance-Windows");

        // 1. symbols_whatlists.bin
        string whatTxt = Path.Combine(root, "symbols_whatlists.txt");
        if (File.Exists(whatTxt))
        {
            var u = SymbolUniverse.Load(new StorageConfig(root) { CustomWatchlistPath = whatTxt });
            string whatBin = Path.Combine(root, "symbols_whatlists.bin");
            BinaryStorage.WriteTickersBinary(whatBin, u.Tickers);
            if (Directory.Exists(winDir))
                BinaryStorage.WriteTickersBinary(Path.Combine(winDir, "symbols_whatlists.bin"), u.Tickers);
            Assert.True(File.Exists(whatBin));
        }

        // 2. symbols_stocks.bin
        string stocksTxt = Path.Combine(root, "symbols_stocks.txt");
        if (File.Exists(stocksTxt))
        {
            var u = SymbolUniverse.Load(new StorageConfig(root) { CustomWatchlistPath = stocksTxt });
            string stocksBin = Path.Combine(root, "symbols_stocks.bin");
            BinaryStorage.WriteTickersBinary(stocksBin, u.Tickers);
            if (Directory.Exists(winDir))
                BinaryStorage.WriteTickersBinary(Path.Combine(winDir, "symbols_stocks.bin"), u.Tickers);
            Assert.True(File.Exists(stocksBin));
        }

        // 3. symbols_meta.bin
        string metaTxt = Path.Combine(root, "symbols_meta.txt");
        if (File.Exists(metaTxt))
        {
            var cfg = new StorageConfig(root);
            _ = SymbolUniverse.ToCompanies(new[] { "FPT" }, cfg);
            string metaBin = Path.Combine(root, "symbols_meta.bin");
            if (File.Exists(metaBin) && Directory.Exists(winDir))
            {
                File.Copy(metaBin, Path.Combine(winDir, "symbols_meta.bin"), overwrite: true);
            }
            Assert.True(File.Exists(metaBin));
        }

        // 4. storage_settings.bin
        string settingsJson = Path.Combine(root, "storage_settings.json");
        if (File.Exists(settingsJson))
        {
            var cfg = StorageConfig.LoadFromFile(settingsJson);
            if (cfg != null)
            {
                string settingsBin = Path.Combine(root, "storage_settings.bin");
                cfg.SaveToFile(settingsBin);
                if (Directory.Exists(winDir))
                    cfg.SaveToFile(Path.Combine(winDir, "storage_settings.bin"));
                Assert.True(File.Exists(settingsBin));
            }
        }

        // 5. last_report_acquisition.bin
        string acqJson = Path.Combine(root, "data", "last_report_acquisition.json");
        if (File.Exists(acqJson))
        {
            var rows = System.Text.Json.JsonSerializer.Deserialize<List<ReportAcquisitionItem>>(await File.ReadAllTextAsync(acqJson)) ?? [];
            if (rows.Count > 0)
            {
                string acqBin = Path.Combine(root, "data", "last_report_acquisition.bin");
                await BinaryStorage.SaveAcquisitionItemsBinaryAsync(acqBin, rows);
                Assert.True(File.Exists(acqBin));
            }
        }
    }
}

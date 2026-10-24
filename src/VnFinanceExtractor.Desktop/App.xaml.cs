using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace VnFinanceExtractor.Desktop;

public partial class App : Application
{
    private int _reportingFailure;
    internal static bool IsSmokeTest { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        IsSmokeTest = e.Args.Contains("--smoke-test", StringComparer.Ordinal);
        if (IsSmokeTest)
        {
            string folder = Environment.GetEnvironmentVariable("VNFINANCE_SMOKE_DIR") ?? Path.Combine(Path.GetTempPath(), "VnFinanceSmoke-" + Guid.NewGuid().ToString("N"));
            VnFinanceExtractor.Infrastructure.Storage.StorageConfig.Default = new(folder) { DesktopExportDirectory = "" };
        }
        DispatcherUnhandledException += OnDispatcherFailure;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ReportFailure(args.ExceptionObject as Exception ?? new Exception("Unhandled startup failure."));
        base.OnStartup(e);
        try
        {
            MainWindow = new MainWindow();
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
            Shutdown(1);
        }
    }

    private void OnDispatcherFailure(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ReportFailure(e.Exception);
        e.Handled = true;
        Shutdown(1);
    }

    internal void ReportFailure(Exception exception)
    {
        if (Interlocked.Exchange(ref _reportingFailure, 1) != 0) return;
        string? logPath = null;
        // This path is independent of storage initialization and works when the EXE directory is read-only.
        foreach (string root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetTempPath() })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            try
            {
                string folder = Path.Combine(root, "VnFinanceExtractor", "logs");
                Directory.CreateDirectory(folder);
                string candidate = Path.Combine(folder, $"startup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
                File.WriteAllText(candidate, $"UTC: {DateTime.UtcNow:O}\nOS: {Environment.OSVersion}\n64-bit: {Environment.Is64BitProcess}\n.NET: {Environment.Version}\nApp: {AppContext.BaseDirectory}\n\n{exception}");
                logPath = candidate;
                break;
            }
            catch (Exception) { /* Preserve the original failure if diagnostic storage is unavailable. */ }
        }
        if (IsSmokeTest) { Console.Error.WriteLine(exception.ToString()); return; }
        try
        {
            MessageBox.Show("VnFinance không thể tiếp tục do lỗi.\n\n" + exception.GetBaseException().Message
                + (logPath == null ? "\n\nKhông ghi được nhật ký lỗi." : "\n\nNhật ký chi tiết: " + logPath),
                "VnFinance — Lỗi khởi động hoặc vận hành", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception) { /* The process may already be terminating. */ }
    }
}

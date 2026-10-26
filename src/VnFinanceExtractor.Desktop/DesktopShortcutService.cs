using System.IO;
using System.Runtime.InteropServices;

namespace VnFinanceExtractor.Desktop;

internal static class DesktopShortcutService
{
    public static string Create()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Shortcut Desktop chỉ hỗ trợ Windows.");
        string directory = Path.GetFullPath(AppContext.BaseDirectory);
        string executable = new[] { "VnFinance.exe", "VnFinanceExtractor.Desktop.exe" }.Select(name => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("Chưa thấy EXE ứng dụng. Tạo shortcut sau khi biên dịch/xuất bản và giải nén đầy đủ.");
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop)) throw new DirectoryNotFoundException("Không xác định được Desktop của tài khoản Windows.");
        string path = Path.Combine(desktop, "VNFinance.lnk");
        Type shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new PlatformNotSupportedException("Windows không cung cấp dịch vụ tạo shortcut.");
        object? shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("Không mở được dịch vụ shortcut Windows.");
            shortcut = ((dynamic)shell).CreateShortcut(path);
            dynamic link = shortcut;
            link.TargetPath = executable;
            link.WorkingDirectory = directory;
            link.IconLocation = executable + ",0";
            link.Description = "VNFinance — Phân tích báo cáo tài chính";
            link.WindowStyle = 1;
            link.Save();
            return path;
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }
}

param([string]$ExecutablePath)
$ErrorActionPreference = 'Stop'
try {
    if (-not $ExecutablePath) {
        $candidates = @('VnFinance.exe', 'VnFinanceExtractor.Desktop.exe') | ForEach-Object { Join-Path $PSScriptRoot $_ }
        $ExecutablePath = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    }
    if (-not $ExecutablePath -or -not (Test-Path -LiteralPath $ExecutablePath -PathType Leaf)) {
        throw 'Khong thay EXE. Hay dat script trong thu muc publish/ZIP da giai nen day du.'
    }
    $resolvedExe = (Resolve-Path -LiteralPath $ExecutablePath).ProviderPath
    if ([IO.Path]::GetExtension($resolvedExe) -ne '.exe') { throw 'Target phai la file EXE cua ung dung.' }
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    if (-not $desktop -or -not (Test-Path -LiteralPath $desktop -PathType Container)) { throw 'Khong tim thay Desktop cua tai khoan Windows.' }
    $shortcutPath = Join-Path $desktop 'VNFinance.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $resolvedExe
    $shortcut.WorkingDirectory = [IO.Path]::GetDirectoryName($resolvedExe)
    $shortcut.IconLocation = "$resolvedExe,0"
    $shortcut.Description = 'VNFinance - Financial Research Workspace'
    $shortcut.WindowStyle = 1
    $shortcut.Save()
    Write-Host "Da tao shortcut: $shortcutPath"
    Write-Host 'Neu di chuyen thu muc phan mem, chay lai script de cap nhat shortcut.'
}
catch { Write-Host "Khong tao duoc shortcut: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
finally {
    if ($shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
    if ($shell) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
}

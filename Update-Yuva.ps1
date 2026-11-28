#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-fA-F0-9]{64}$')]
    [string] $Sha256
)

$ErrorActionPreference = 'Stop'

function Assert-OrdinaryFile([string] $Path) {
    if ($Path -notmatch '^[a-zA-Z]:\\') {
        throw 'Yuva güncellemesi yerel bir dosya yolu gerektirir.'
    }
    $file = Get-Item -LiteralPath $Path -Force
    if ($file -isnot [IO.FileInfo] -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Yuva güncellemesi yalnızca bağlantı olmayan normal dosyaları kabul eder.'
    }
    for ($folder = $file.Directory; $null -ne $folder; $folder = $folder.Parent) {
        if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Yuva güncelleme yolu bir dosya sistemi bağlantısı içeriyor.'
        }
    }
}

function Assert-YuvaClosed([string] $InstalledExe, [string] $InstalledWatchdog) {
    foreach ($process in (Get-Process -Name 'Yuva', 'Yuva.Watchdog' -ErrorAction SilentlyContinue)) {
        try { $processPath = $process.Path }
        catch { $processPath = $null }
        if (!$processPath -or $processPath -ieq $InstalledExe -or $processPath -ieq $InstalledWatchdog) {
            throw 'Yuva veya izleyicisi hâlâ çalışıyor. Ebeveyn seçeneklerinde Durdur seçeneğini kullanıp yeniden dene.'
        }
    }
}

$profileData = [Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)
if ([string]::IsNullOrWhiteSpace($profileData)) {
    throw 'Bu Windows hesabının AppData klasörü bulunamadı.'
}
$root = Join-Path $profileData 'Yuva'
$app = Join-Path $root 'app'
$source = Join-Path $PSScriptRoot 'Yuva.exe'
$installed = Join-Path $app 'Yuva.exe'
$watchdog = Join-Path $app 'Yuva.Watchdog.exe'
$state = Join-Path $root 'data\state.bin'
$config = Join-Path $root 'data\config.json'

if ($source -ieq $installed) {
    throw 'Güncelleme betiğini yeni Yuva paketinin klasöründen çalıştır.'
}
foreach ($file in @($source, $installed, $watchdog, $state, $config)) {
    Assert-OrdinaryFile $file
}
$drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($installed))
if ($drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.DriveFormat -ne 'NTFS') {
    throw 'Yuva güncellemesi yerel bir NTFS kurulum diski gerektirir.'
}
Assert-YuvaClosed $installed $watchdog

$unique = [Guid]::NewGuid().ToString('N')
$staged = Join-Path $app "Yuva-$unique.new"
$backup = Join-Path $app "Yuva-$unique.backup"
$created = $false
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$ownsUpdate = $false
$mutex = [Threading.Mutex]::new($true, "Local\Yuva.Update.$sid", [ref] $ownsUpdate)
try {
    if (!$ownsUpdate) { throw 'Bu hesapta başka bir Yuva güncellemesi sürüyor.' }
    $output = [IO.File]::Open($staged, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $created = $true
    try {
        $inputFile = [IO.File]::OpenRead($source)
        try {
            $inputFile.CopyTo($output)
            $output.Flush($true)
        }
        finally { $inputFile.Dispose() }
    }
    finally { $output.Dispose() }

    if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ine $Sha256) {
        throw 'Yeni Yuva.exe güvenilen SHA-256 değeriyle eşleşmiyor.'
    }
    if ((Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash -ieq $Sha256) {
        Write-Output 'Kurulu Yuva.exe paketle aynı.'
        return
    }

    foreach ($file in @($installed, $watchdog, $state, $config, $staged)) {
        Assert-OrdinaryFile $file
    }
    Assert-YuvaClosed $installed $watchdog
    try {
        [IO.File]::Replace($staged, $installed, $backup)
    }
    catch {
        if (![IO.File]::Exists($installed) -and [IO.File]::Exists($backup)) {
            try {
                Assert-OrdinaryFile $backup
                [IO.File]::Move($backup, $installed)
            }
            catch { throw "Önceki Yuva.exe geri taşınamadı. Güvenli kopya $backup konumunda." }
        }
        throw 'Yuva.exe değiştirilemedi. Dosyanın kullanımda olmadığını ve klasöre yazabildiğini kontrol et.'
    }
    try { [IO.File]::Delete($backup) }
    catch { Write-Warning "Önceki Yuva.exe kopyası $backup konumunda kaldı." }
    Write-Output 'Yuva.exe güncellendi. Uygulamayı açıp ebeveyn parolasıyla yeniden başlat.'
}
finally {
    if ($created) {
        try { [IO.File]::Delete($staged) }
        catch { Write-Warning "Geçici güncelleme dosyası $staged konumunda kaldı." }
    }
    if ($ownsUpdate) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}

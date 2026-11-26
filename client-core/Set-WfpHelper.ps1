[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [string] $Source,
    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [ValidatePattern('^[0-9A-Fa-f]{64}$')]
    [string] $Sha256,
    [Parameter(Mandatory, ParameterSetName = 'Remove')]
    [switch] $Remove
)

$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess) {
    throw '64 bit Windows PowerShell uygulamasını yönetici olarak açın.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Bu komutu yönetici yetkisiyle çalıştırın.'
}

$programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
if ([string]::IsNullOrEmpty($programFiles)) {
    throw 'Program Files klasörü bulunamadı.'
}
$directory = Join-Path $programFiles 'Yuva'
$destination = Join-Path $directory 'Yuva.Filter.exe'

$administrators = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
$users = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545')
$trustedInstaller = 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
$trustedWriters = @($administrators.Value, $system.Value, $identity.User.Value, $trustedInstaller)
$mutationRights = [int][Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
$mutationRights = $mutationRights -bor 0x50000000 # GENERIC_WRITE and GENERIC_ALL

function Assert-ProtectedItem([string] $Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "$Path bir yeniden ayrıştırma noktası içeriyor."
    }
    $acl = Get-Acl -LiteralPath $Path
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trustedWriters) {
        throw "$Path güvenilen yönetici hesabına ait olmalı."
    }
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $mutationRights) -and
            -not ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -and
            $rule.IdentityReference.Value -notin $trustedWriters) {
            throw "Standart bir kullanıcı $Path konumuna yazabiliyor."
        }
    }
}

if (Test-Path -LiteralPath $directory) {
    Assert-ProtectedItem $directory
}
if (Test-Path -LiteralPath $destination) {
    Assert-ProtectedItem $destination
}

if ($Remove) {
    if (Test-Path -LiteralPath $destination -PathType Leaf) {
        [IO.File]::Delete($destination)
    }
    if ((Test-Path -LiteralPath $directory -PathType Container) -and
        -not (Get-ChildItem -LiteralPath $directory -Force | Select-Object -First 1)) {
        [IO.Directory]::Delete($directory, $false)
    }
    Write-Output "Yuva WFP yardımcısı kaldırıldı."
    return
}

$sourceFile = Get-Item -LiteralPath $Source
if ($sourceFile.PSIsContainer -or $sourceFile.Name -ne 'Yuva.Filter.exe') {
    throw 'Doğrulanmış Yuva.Filter.exe derlemesini seçin.'
}

$sourceStream = [IO.File]::Open($sourceFile.FullName, 'Open', 'Read', 'Read')
try {
    $hash = (Get-FileHash -Algorithm SHA256 -InputStream $sourceStream).Hash
    if ($hash -ine $Sha256) {
        throw 'Yuva.Filter.exe SHA-256 değeri eşleşmedi.'
    }
    $sourceStream.Position = 0
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        Assert-ProtectedItem $directory
    }
    $protection = [Security.AccessControl.DirectorySecurity]::new()
    $protection.SetAccessRuleProtection($true, $false)
    $protection.SetOwner($administrators)
    foreach ($sid in @($administrators, $system, $users)) {
        $rights = if ($sid -eq $users) { 'ReadAndExecute' } else { 'FullControl' }
        $rule = [Security.AccessControl.FileSystemAccessRule]::new($sid, $rights, 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $protection.AddAccessRule($rule)
    }
    Set-Acl -LiteralPath $directory -AclObject $protection

    $temporary = Join-Path $directory ("Yuva.Filter." + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $targetStream = [IO.File]::Open($temporary, 'CreateNew', 'Write', 'None')
        try {
            $sourceStream.CopyTo($targetStream)
        } finally {
            $targetStream.Dispose()
        }
        if (Test-Path -LiteralPath $destination -PathType Leaf) {
            [IO.File]::Replace($temporary, $destination, [NullString]::Value)
        } else {
            [IO.File]::Move($temporary, $destination)
        }
        Write-Output "Yuva WFP yardımcısı $destination konumuna kuruldu."
    } finally {
        [IO.File]::Delete($temporary)
    }
} finally {
    $sourceStream.Dispose()
}

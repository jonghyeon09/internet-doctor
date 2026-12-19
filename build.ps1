# Tests, builds and checks the one file that is given to friends: dist\InternetDoctor.exe
# Run it from any folder:  powershell -File <path>\build.ps1
# ASCII only, because Windows PowerShell 5.1 misreads other text in files without a BOM.

$ErrorActionPreference = 'Stop'
$maxBytes = 10MB
$exeName = 'InternetDoctor.exe'
$project = Join-Path $PSScriptRoot 'src\InternetDoctor'
$tests = Join-Path $PSScriptRoot 'tests\InternetDoctor.Tests'
$dist = Join-Path $PSScriptRoot 'dist'
$target = Join-Path $dist $exeName

function Find-Dotnet {
    $onPath = Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($onPath) { return $onPath.Source }
    $installed = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $installed) { return $installed }
    throw 'The .NET SDK was not found. Install it, then run this script again.'
}

function Invoke-Dotnet([string[]] $Arguments, [string] $Step) {
    & $dotnet $Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Step failed (exit code $LASTEXITCODE). Nothing was put in dist." }
}

# The bytes are searched as UTF-8 (type names, build paths) and as UTF-16 (strings in code).
function Test-Contains([byte[]] $Bytes, [string] $Text) {
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $all = $latin1.GetString($Bytes)
    foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
        if ($all.IndexOf($latin1.GetString($encoding.GetBytes($Text)), [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
    }
    return $false
}

# Start without an older result, so a failed run can't be mistaken for a fresh one. Nothing else is ever deleted.
if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target }

$dotnet = Find-Dotnet

# A short output folder: the default one can be too long for the test runner, which then finds no tests.
$testOutput = Join-Path $env:TEMP 'idt'
Invoke-Dotnet @('test', $tests, '-o', $testOutput, '--filter', 'Category!=Live', '--', 'RunConfiguration.TreatNoTestsAsError=true') 'Testing'
Invoke-Dotnet @('build', $project, '-c', 'Release', '--no-incremental') 'Building'

$built = Join-Path $project "bin\Release\net48\$exeName"
$bytes = [IO.File]::ReadAllBytes($built)
foreach ($demo in 'InternetDoctor.Ui.Demo', '--demo') {
    if (Test-Contains $bytes $demo) { throw "The Release exe contains demo code ('$demo')." }
}
foreach ($private in $env:USERPROFILE, $PSScriptRoot) {
    if ($private -and (Test-Contains $bytes $private)) { throw 'The Release exe contains a folder path of this PC.' }
}

if (-not (Test-Path -LiteralPath $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }
Copy-Item -LiteralPath $built -Destination $target

$files = @(Get-ChildItem -LiteralPath $dist -Recurse -Force)
if ($files.Count -ne 1 -or $files[0].FullName -ne $target) {
    throw "dist must hold only $exeName, but there is more in it. Move the rest away yourself; this script does not delete it."
}
if ($files[0].Length -ge $maxBytes) { throw "$exeName is $($files[0].Length) bytes. It must be smaller than $maxBytes." }

# Not Get-FileHash: it is missing when 5.1 is started from a newer PowerShell.
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($target))).Replace('-', '') } finally { $sha.Dispose() }

Write-Host ''
Write-Host "File:    $target"
Write-Host "Size:    $($files[0].Length) bytes"
Write-Host "SHA-256: $hash"

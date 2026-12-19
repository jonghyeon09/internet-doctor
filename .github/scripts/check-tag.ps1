# Stops a release whose tag does not match the version of the app.
# ASCII only, because Windows PowerShell 5.1 misreads other text in files without a BOM.
param([Parameter(Mandatory)] [string] $Tag)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\..\src\InternetDoctor\InternetDoctor.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($Tag -cne "v$version") {
    Write-Host "The tag is '$Tag', but the app is version $version. The tag must be 'v$version'."
    exit 1
}
Write-Host "The tag matches version $version."
exit 0

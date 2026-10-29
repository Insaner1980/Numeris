[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PublishDir
)

$ErrorActionPreference = 'Stop'
$projectDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'Numeris'
$xamlFiles = Get-ChildItem -File -Path @(
    (Join-Path $projectDir '*.xaml'),
    (Join-Path $projectDir 'Controls\*.xaml'),
    (Join-Path $projectDir 'Themes\*.xaml'),
    (Join-Path $projectDir 'Views\*.xaml')
)

foreach ($xaml in $xamlFiles) {
    $relativePath = $xaml.FullName.Substring($projectDir.TrimEnd('\').Length + 1)
    $compiledPath = [IO.Path]::ChangeExtension($relativePath, '.xbf')
    $publishedFile = Join-Path $PublishDir $compiledPath
    if (-not (Test-Path -LiteralPath $publishedFile -PathType Leaf) -or
        (Get-Item -LiteralPath $publishedFile).Length -eq 0) {
        throw "Published UI resource is missing or empty: $compiledPath"
    }
}

Write-Host "PASS Published UI resources: $($xamlFiles.Count) XBF files."

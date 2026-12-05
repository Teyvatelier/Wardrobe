$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/SkinSwitchNative/SkinSwitchNative.csproj'
$release = Join-Path $PSScriptRoot 'release'
$work = Join-Path ([IO.Path]::GetTempPath()) ('wardrobe-build-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$standalone = Join-Path $work 'standalone'
try {
    & dotnet publish $project -c Release -o $publish --artifacts-path (Join-Path $work 'artifacts')
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $standalone --artifacts-path (Join-Path $work 'standalone-artifacts') -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true
    if ($LASTEXITCODE -ne 0) { throw "Standalone publish failed with exit code $LASTEXITCODE" }
    $binary = Join-Path $standalone 'SkinSwitchNative.exe'
    $extraFiles = @(Get-ChildItem -LiteralPath $standalone -File -Recurse | Where-Object { $_.FullName -ne $binary })
    if (!(Test-Path -LiteralPath $binary -PathType Leaf) -or $extraFiles.Count) {
        throw "Expected a single executable. Additional publish files: $($extraFiles.Name -join ', ')"
    }
    $null = New-Item -ItemType Directory -Path $release -Force
    $archive = Join-Path $work 'Genshin-Wardrobe-Windows-x64.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $archive)
    Copy-Item -LiteralPath $archive -Destination $release -Force
    $download = Join-Path $release 'Genshin-Wardrobe-Windows-x64.exe'
    Copy-Item -LiteralPath $binary -Destination $download -Force
    Write-Output $download
    Write-Output (Join-Path $release (Split-Path $archive -Leaf))
}
finally {
    if ((Test-Path -LiteralPath $work) -and
        ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($work)) -eq [IO.Path]::GetTempPath().TrimEnd('\','/')) -and
        ((Split-Path $work -Leaf) -match '^wardrobe-build-[a-f0-9]{32}$')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}

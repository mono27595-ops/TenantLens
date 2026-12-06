# Builds a small Release copy of Tenant Lens in dist\TenantLens.
# .NET only trims apps that bundle the runtime, so this makes a trimmed build
# first and takes the two large Windows libraries from it for the normal build.
# Run it again after every code change: the trimmed files match the code they were made from.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$project = 'TenantLens.csproj'
$dist = Join-Path $PSScriptRoot 'dist\TenantLens'
$trimmed = Join-Path ([IO.Path]::GetTempPath()) ('TenantLens-' + [guid]::NewGuid())

function Clear-Release {
    foreach ($dir in 'bin\Release', 'obj\Release') {
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    }
}

try {
    Clear-Release
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishTrimmed=true -p:TrimMode=partial -o $trimmed
    if ($LASTEXITCODE -ne 0) { throw 'The trimmed build failed.' }

    Clear-Release
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    # No debug symbols: they are not needed to run the app and contain paths from this PC.
    dotnet build $project -c Release -p:DebugType=none -o $dist
    if ($LASTEXITCODE -ne 0) { throw 'The Release build failed.' }

    foreach ($file in 'Microsoft.Windows.SDK.NET.dll', 'Microsoft.WinUI.dll') {
        Copy-Item (Join-Path $trimmed $file) $dist -Force
    }
}
finally {
    if (Test-Path $trimmed) { Remove-Item $trimmed -Recurse -Force }
}

$size = (Get-ChildItem $dist -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
'Done: {0} ({1:N1} MB)' -f $dist, $size

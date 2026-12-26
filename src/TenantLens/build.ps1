# Builds Tenant Lens as one small file: dist\TenantLens\TenantLens.exe, from the repository root
# .NET only trims apps that bundle the runtime, so this makes a trimmed build
# first and packs the two large Windows libraries from it into the final .exe.
# Run it again after every code change: the trimmed files match the code they were made from.
# Packages are restored in locked mode: only the exact versions in packages.lock.json are used.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$project = 'TenantLens.csproj'
$dist = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\dist\TenantLens'))
$trimmed = Join-Path ([IO.Path]::GetTempPath()) ('TenantLens-' + [guid]::NewGuid())

function Clear-Release {
    foreach ($dir in 'bin\Release', 'obj\Release') {
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    }
}

try {
    Clear-Release
    dotnet publish $project -c Release -r win-x64 -p:RestoreLockedMode=true --self-contained true -p:PublishTrimmed=true -p:TrimMode=partial -o $trimmed
    if ($LASTEXITCODE -ne 0) { throw 'The trimmed build failed.' }

    Clear-Release
    # Empty the folder instead of deleting it, so an Explorer window open on it does not stop the build.
    if (Test-Path $dist) { Get-ChildItem $dist -Force | Remove-Item -Recurse -Force }
    # No debug symbols: they are not needed to run the app and contain paths from this PC.
    dotnet publish $project -c Release -r win-x64 -p:RestoreLockedMode=true --self-contained false -p:PublishSingleFile=true -p:DebugType=none "-p:TrimmedLibraries=$trimmed" -o $dist
    if ($LASTEXITCODE -ne 0) { throw 'The Release build failed.' }
}
finally {
    if (Test-Path $trimmed) { Remove-Item $trimmed -Recurse -Force }
}

$size = (Get-ChildItem $dist -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
'Done: {0} ({1:N1} MB)' -f $dist, $size

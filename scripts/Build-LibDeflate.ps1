param([string]$BuildDirectory = "$PSScriptRoot/../artifacts/libdeflate")

$ErrorActionPreference = 'Stop'
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
New-Item -ItemType Directory -Force -Path $BuildDirectory | Out-Null
$archive = Join-Path $BuildDirectory 'libdeflate-1.27.tar.gz'
Invoke-WebRequest 'https://github.com/ebiggers/libdeflate/releases/download/v1.27/libdeflate-1.27.tar.gz' -OutFile $archive
if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne 'fd87458fadf2cbac51d66762c81f41ed7c7a2bb42047f3c4e6cb74675bae9c72') {
    throw 'libdeflate source checksum mismatch.'
}
tar -xf $archive -C $BuildDirectory
if ($LASTEXITCODE -ne 0) { throw 'Source extraction failed.' }
$source = Join-Path $BuildDirectory 'libdeflate-1.27'
$build = Join-Path $BuildDirectory 'build'
cmake -S $source -B $build -A x64 -DCMAKE_POLICY_DEFAULT_CMP0091=NEW -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded -DLIBDEFLATE_BUILD_STATIC_LIB=OFF -DLIBDEFLATE_BUILD_GZIP=OFF
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
cmake --build $build --config Release
if ($LASTEXITCODE -ne 0) { throw 'libdeflate build failed.' }
$native = Join-Path $PSScriptRoot '../src/cs/RedFox.Imaging.Formats/runtimes/win-x64/native'
New-Item -ItemType Directory -Force -Path $native | Out-Null
$dll = Get-ChildItem $build -Recurse -Filter deflate.dll | Select-Object -First 1
if (!$dll) { throw 'deflate.dll was not produced.' }
Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $native 'libdeflate.dll')
Copy-Item -LiteralPath (Join-Path $source 'COPYING') -Destination (Join-Path $PSScriptRoot '../licenses/LibDeflate-LICENSE')

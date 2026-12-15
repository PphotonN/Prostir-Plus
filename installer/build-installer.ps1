# Builds dist\installer\Prostir-Setup-<version>.exe: one file with everything in it.
#   1. publishes Prostir+ self-contained (.NET 8 included) for win-x64
#   2. packs it into payload.zip
#   3. compiles installer\Setup.cs with the C# compiler that ships with Windows,
#      embedding payload.zip, the version and the icon
# Needs only the .NET 8 SDK. Temporary files go to obj\installer and are removed.
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'obj\installer'
$out = Join-Path $root 'dist\installer'

[xml]$proj = Get-Content (Join-Path $root 'src\Prostir.csproj')
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'No <Version> in src\Prostir.csproj' }

if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work, $out | Out-Null
$app = Join-Path $work 'app'

Write-Host "Publishing Prostir+ $version (self-contained)..."
dotnet publish (Join-Path $root 'src\Prostir.csproj') -c $Configuration -r win-x64 --self-contained true `
    -p:DebugType=none -p:GenerateDocumentationFile=false -o $app -v:q -nologo
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Get-ChildItem $app -Filter *.xml | Remove-Item

Write-Host 'Packing...'
$payload = Join-Path $work 'payload.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app, $payload, [IO.Compression.CompressionLevel]::Optimal, $false)
Set-Content -Path (Join-Path $work 'version.txt') -Value $version -NoNewline -Encoding ascii

Write-Host 'Compiling Setup...'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$setup = Join-Path $out "Prostir-Setup-$version.exe"
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$setup" `
    "/win32icon:$(Join-Path $root 'src\Prostir.ico')" `
    "/win32manifest:$(Join-Path $PSScriptRoot 'setup.manifest')" `
    "/resource:$payload,payload.zip" "/resource:$(Join-Path $work 'version.txt'),version.txt" `
    "/reference:$fx\System.IO.Compression.dll" "/reference:$fx\System.IO.Compression.FileSystem.dll" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    (Join-Path $PSScriptRoot 'Setup.cs')
if ($LASTEXITCODE) { throw 'Setup did not compile' }

Remove-Item -Recurse -Force $work
$mb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "Done: $setup ($mb MB)"

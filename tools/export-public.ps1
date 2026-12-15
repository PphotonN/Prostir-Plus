# Makes the public copy of Prostir+ with a clean history: the files of this working tree that git
# knows or would add (tracked + new, minus .gitignore), without legacy/, in a new folder with its own
# git repository. This repository and its history stay as they are.
#
#   tools\export-public.ps1 -Target D:\path\Prostir-Plus             copy + git init, nothing committed
#   tools\export-public.ps1 -Target ... -Commit                       + one first commit
#   tools\export-public.ps1 -Target ... -Commit -Remote <url>         + remote "origin" (push it yourself)
param(
    [Parameter(Mandatory)] [string]$Target,
    [switch]$Commit,
    [string]$Remote = 'https://github.com/PphotonN/Prostir-Plus.git',
    [string]$Message = 'Prostir+ 1.0.0'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (Test-Path $Target) {
    if (Get-ChildItem -Force $Target | Select-Object -First 1) { throw "$Target is not empty" }
} else { New-Item -ItemType Directory $Target | Out-Null }

$files = git -C $root ls-files --cached --others --exclude-standard |
    Where-Object { $_ -notlike 'legacy/*' -and (Test-Path (Join-Path $root $_) -PathType Leaf) }
foreach ($f in $files) {
    $to = Join-Path $Target $f
    New-Item -ItemType Directory -Force (Split-Path -Parent $to) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $f) -Destination $to
}
Write-Host "$($files.Count) files copied to $Target"

git -C $Target init -q -b main
if ($Remote) { git -C $Target remote add origin $Remote }
if ($Commit) {
    git -C $Target add -A
    git -C $Target commit -q -m $Message
    git -C $Target log --oneline
}
Write-Host 'Nothing was pushed.'

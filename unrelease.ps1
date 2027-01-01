# Takes back the last version you published: deletes its GitHub release and its tag.
#   cd D:\WinPlus; powershell -ExecutionPolicy Bypass -File .\unrelease.ps1
# A specific version instead of the last one:
#   powershell -ExecutionPolicy Bypass -File .\unrelease.ps1 4.4
# Wibn that hasn't updated yet won't see it anymore (the "new version" notice goes to the
# release before it). A Wibn that already installed it keeps it: nothing is uninstalled.
# Your code and commits stay as they are; you can publish the same number again later.
# Never the "discord-mod" release (the Discord add-ons Wibn downloads): it isn't a version.
param([string]$Version = "")
$ErrorActionPreference = "Continue"  # native tools write to stderr; check $LASTEXITCODE instead
Set-Location $PSScriptRoot
$repo = "YosefY77/wibn"
function Fail($m) { Write-Host $m -ForegroundColor Red; exit 1 }

if ($Version) {
    if ($Version -notmatch '^\d+\.\d+$') { Fail "Use two numbers, like 4.4" }
    $tag = "v$Version"
} else {
    $tag = (gh release list -R $repo --limit 30 --json tagName -q '.[].tagName' 2>$null) | Where-Object { $_ -and $_.Trim() -ne 'discord-mod' } | Select-Object -First 1
    if ($LASTEXITCODE -ne 0 -or -not $tag) { Fail "No published version found (or gh isn't signed in)." }
    $tag = $tag.Trim()
}

gh release view $tag -R $repo 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) { Fail "$tag isn't published." }

Write-Host "This deletes the release $tag (its installer and its tag) from GitHub." -ForegroundColor Yellow
$answer = Read-Host "Type yes to delete it"
if ($answer -ne "yes") { Write-Host "Nothing deleted."; exit 0 }

gh release delete $tag -R $repo --yes --cleanup-tag
if ($LASTEXITCODE -ne 0) { Fail "Could not delete $tag (see above)." }
git tag -d $tag 2>$null | Out-Null   # the local copy of the tag too, if there is one

$now = (gh release list -R $repo --limit 30 --json tagName -q '.[].tagName' 2>$null) | Where-Object { $_ -and $_.Trim() -ne 'discord-mod' } | Select-Object -First 1
if ($now) { Write-Host "Deleted $tag. The latest version is now $($now.Trim())." -ForegroundColor Green }
else { Write-Host "Deleted $tag. No published versions are left." -ForegroundColor Green }

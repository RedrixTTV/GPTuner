# Bumps version.txt.
#   minor (default): 1.3.0 -> 1.4.0. After 1.9.x the next one is 2.0.0, never 1.10.0.
#   patch:           1.3.0 -> 1.3.1
#   major:           1.3.0 -> 2.0.0
param([ValidateSet('minor', 'patch', 'major')][string]$Part = 'minor')
$file = Join-Path $PSScriptRoot '..\version.txt'
$v = (Get-Content $file -Raw).Trim()
if ($v -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "version.txt should hold a version like 1.3.0, found '$v'" }
$major = [int]$Matches[1]; $minor = [int]$Matches[2]; $patch = [int]$Matches[3]
switch ($Part) {
  'major' { $major++; $minor = 0; $patch = 0 }
  'minor' { $minor++; $patch = 0; if ($minor -ge 10) { $major++; $minor = 0 } }
  'patch' { $patch++ }
}
$new = "$major.$minor.$patch"
Set-Content -Path $file -Value $new -NoNewline
Write-Host "Version: $v -> $new"

<#
Checks that a release tag, the built plugin and the release notes agree. Throws on any mismatch.

  v3.0.0         Release. Assembly, file and product versions must all be 3.0.0.
  v3.0.0-beta.1  Pre-release. Assembly version 3.0.0, product version 3.0.0-beta.1, and a file
                 version below 3.0.0 (for example 2.99.0.1). KeePass compares file versions, so a
                 beta numbered 3.0.0 would never be offered the final 3.0.0.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Tag,
    [Parameter(Mandatory)] [string]$PluginPath,
    [string]$NotesDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs/releases')
)

$ErrorActionPreference = 'Stop'

if ($Tag -cnotmatch '\Av(?<base>(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))(?<beta>-beta\.[1-9][0-9]*)?\z') {
    throw 'Release tag must look like v3.0.0 or v3.0.0-beta.1.'
}
$base = $Matches['base']
$prerelease = [bool]$Matches['beta']
$product = $Tag.Substring(1)

$path = (Resolve-Path -LiteralPath $PluginPath).Path
$assembly = [System.Reflection.AssemblyName]::GetAssemblyName($path).Version
$info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path)
$file = [version]$info.FileVersion

if ($assembly.ToString(3) -cne $base) { throw "Release tag does not match assembly version $assembly." }
if ($info.ProductVersion -cne $product) { throw "Release tag does not match product version $($info.ProductVersion)." }
if ($prerelease) {
    if ($file -ge [version]$base) { throw "Pre-release file version $file must be below $base." }
}
elseif ($file.ToString(3) -cne $base) { throw "Release tag does not match file version $file." }

$notes = Join-Path $NotesDirectory "$Tag.md"
if (-not (Test-Path -LiteralPath $notes)) { throw "Release notes missing for $Tag." }
if ((Get-Content -LiteralPath $notes -Raw) -match '(?m)^> DRAFT') { throw "Release notes for $Tag are still marked DRAFT." }

[pscustomobject]@{ Tag = $Tag; Prerelease = $prerelease }

# Exercises verify-release.ps1 against small compiled assemblies. Run with PowerShell 7 on Windows.
$ErrorActionPreference = 'Stop'
$verify = Join-Path $PSScriptRoot 'verify-release.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) "KeeChallenge-release-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $dir | Out-Null
$failed = 0

function New-Plugin([string]$Name, [string]$Assembly, [string]$File, [string]$Product) {
    $path = Join-Path $dir "$Name.dll"
    $source = Join-Path $dir "$Name.cs"
    Set-Content -LiteralPath $source @"
[assembly: System.Reflection.AssemblyVersion("$Assembly")]
[assembly: System.Reflection.AssemblyFileVersion("$File")]
[assembly: System.Reflection.AssemblyInformationalVersion("$Product")]
"@
    # The .NET Framework compiler writes the file version resource; PowerShell 7's Add-Type does not.
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library "/out:$path" $source | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Could not compile test assembly $Name." }
    $path
}

function Test-Case([string]$Name, [string]$Tag, [string]$Plugin, [string]$Expected) {
    try { $actual = "prerelease=$((& $verify -Tag $Tag -PluginPath $Plugin -NotesDirectory $dir).Prerelease)" }
    catch { $actual = $_.Exception.Message }
    if ($actual -like $Expected) { Write-Host "PASS: $Name" }
    else { $script:failed++; Write-Host "FAIL: $Name - expected '$Expected', got '$actual'" }
}

try {
    foreach ($tag in 'v3.0.0', 'v3.0.0-beta.1', 'v3.0.0-beta.2') { Set-Content (Join-Path $dir "$tag.md") "# $tag" }
    Set-Content (Join-Path $dir 'v3.0.1.md') "# v3.0.1`n`n> DRAFT - not released."
    $final = New-Plugin 'Final' '3.0.0.0' '3.0.0.0' '3.0.0'
    $beta = New-Plugin 'Beta' '3.0.0.0' '2.99.0.1' '3.0.0-beta.1'
    $high = New-Plugin 'High' '3.0.0.0' '3.0.0.0' '3.0.0-beta.1'
    $stale = New-Plugin 'Stale' '3.0.0.0' '2.99.0.1' '3.0.0'
    $draft = New-Plugin 'Draft' '3.0.1.0' '3.0.1.0' '3.0.1'
    $noNotes = New-Plugin 'NoNotes' '3.0.2.0' '3.0.2.0' '3.0.2'

    Test-Case 'final release' 'v3.0.0' $final 'prerelease=False'
    Test-Case 'beta' 'v3.0.0-beta.1' $beta 'prerelease=True'
    Test-Case 'beta tag on a final build' 'v3.0.0-beta.1' $final '*product version*'
    Test-Case 'final tag on a beta build' 'v3.0.0' $beta '*product version*'
    Test-Case 'wrong beta number' 'v3.0.0-beta.2' $beta '*product version*'
    Test-Case 'beta that hides the final update' 'v3.0.0-beta.1' $high '*must be below*'
    Test-Case 'final with a beta file version' 'v3.0.0' $stale '*file version*'
    Test-Case 'wrong version' 'v3.0.1' $final '*assembly version*'
    Test-Case 'notes marked draft' 'v3.0.1' $draft '*still marked DRAFT*'
    Test-Case 'notes missing' 'v3.0.2' $noNotes '*notes missing*'
    foreach ($bad in '3.0.0', 'V3.0.0', 'v3.0', 'v3.0.0.0', 'v3.0.0-beta', 'v3.0.0-beta.0', 'v3.0.0-rc.1', 'v03.0.0', "v3.0.0`n", 'v3.0.0";exit') {
        Test-Case "bad tag '$($bad.Trim())'" $bad $final '*must look like*'
    }
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force }
if ($failed) { throw "$failed release tag checks failed." }
Write-Host 'RESULT: PASS (0 failed)'

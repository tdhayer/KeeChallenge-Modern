<#
.SYNOPSIS
    Regenerates the golden KeeChallenge fixtures. Do NOT run this casually.

.DESCRIPTION
    The committed fixtures are a compatibility contract: they were written by the
    KeeChallenge 2.0.9 metadata writer (commit 7ed4eb4) and every later build must
    keep opening them. Regenerating them with a newer build defeats their purpose.
    Only run this against a 2.0.9 build, and only to add new fixtures.

    The sidecars are written by the plugin's own private EncryptAndSave method
    (invoked by reflection), so they are byte-for-byte what 2.0.9 produces apart
    from the random challenge and IV. The 1.x-format sidecars are derived from a
    2.0.9 sidecar by removing elements that 1.x did not write; the 1.5 writer is
    otherwise identical (see tag 1.5, KeeChallenge/src/KeeChallenge.cs).

    The databases are written by KeePass 2.61 with the composite key KeePass
    builds for a key provider: KcpCustomKey(providerName, secret, hash: true).
    The regression tests open them through KeePass's own KeyUtil.CreateKey path,
    which verifies that assumption.

    The secrets are TEST VALUES ONLY and are published in README.md.
#>
param(
    [Parameter(Mandatory)] [string]$PluginDll,
    [Parameter(Mandatory)] [string]$KeePassExe,
    [Parameter(Mandatory)] [string]$OutDir
)
$ErrorActionPreference = 'Stop'
$kp = [Reflection.Assembly]::LoadFrom((Resolve-Path $KeePassExe))
$plugin = [Reflection.Assembly]::LoadFrom((Resolve-Path $PluginDll))
if ($plugin.GetName().Version.ToString(3) -ne '2.0.9') { throw "Fixtures must be generated with KeeChallenge 2.0.9." }
New-Item -ItemType Directory -Force $OutDir | Out-Null

function T($asm, $n) { $asm.GetType($n, $true) }
function New0($t) { $t.GetConstructor([Type]::EmptyTypes).Invoke(@()) }
$np = [Reflection.BindingFlags]'NonPublic,Instance'
$Prov = T $plugin 'KeeChallenge.KeeChallengeProv'
$IOC = T $kp 'KeePassLib.Serialization.IOConnectionInfo'
$PwDatabase = T $kp 'KeePassLib.PwDatabase'
$CompositeKey = T $kp 'KeePassLib.Keys.CompositeKey'
$KcpCustomKey = T $kp 'KeePassLib.Keys.KcpCustomKey'
$KcpPassword = T $kp 'KeePassLib.Keys.KcpPassword'
$PwEntry = T $kp 'KeePassLib.PwEntry'
$ProtectedString = T $kp 'KeePassLib.Security.ProtectedString'
$providerName = $Prov.GetField('m_name').GetRawConstantValue()

function Hex([string]$h) { [byte[]]($h -split '(..)' -ne '' | ForEach-Object { [Convert]::ToByte($_, 16) }) }

function Write-Sidecar([string]$path, [byte[]]$secret, [bool]$lt64) {
    $p = New0 $Prov
    $p.LT64 = $lt64
    $Prov.GetField('mInfo', $np).SetValue($p, $IOC::FromPath($path))
    $ok = $Prov.GetMethod('EncryptAndSave', $np).Invoke($p, @(, [byte[]]$secret.Clone()))
    if (-not $ok) { throw "EncryptAndSave failed for $path" }
}

function Write-Database([string]$path, [byte[]]$secret, [string]$password, [string]$title) {
    $key = New0 $CompositeKey
    if ($password) { $key.AddUserKey($KcpPassword.GetConstructor(@([string])).Invoke(@($password))) }
    $key.AddUserKey($KcpCustomKey.GetConstructor(@([string], [byte[]], [bool])).Invoke(@($providerName, [byte[]]$secret.Clone(), $true)))
    $db = New0 $PwDatabase
    $db.New($IOC::FromPath($path), $key)
    $db.Name = 'KeeChallenge fixture'
    $e = $PwEntry.GetConstructor(@([bool], [bool])).Invoke(@($true, $true))
    $e.Strings.Set('Title', $ProtectedString.GetConstructor(@([bool], [string])).Invoke(@($false, $title)))
    $e.Strings.Set('Password', $ProtectedString.GetConstructor(@([bool], [string])).Invoke(@($true, 'fixture-entry-password')))
    $db.RootGroup.AddEntry($e, $true)
    $db.Save($null)
    $db.Close()
}

function Remove-Element([string]$path, [string[]]$names) {
    $xml = New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $xml.Load($path)
    foreach ($n in $names) { $node = $xml.SelectSingleNode("/data/$n"); if ($node) { [void]$node.ParentNode.RemoveChild($node) } }
    $xml.Save($path)
}

$fixtures = @(
    @{ Name = 'v2.0.9-lt64-off';               Secret = '00112233445566778899AABBCCDDEEFF00112233'; Lt64 = $false; Password = $null;              Strip = @() },
    @{ Name = 'v2.0.9-lt64-on';                Secret = '0123456789ABCDEF0123456789ABCDEF01234567'; Lt64 = $true;  Password = $null;              Strip = @() },
    @{ Name = 'v2.0.9-lt64-off-with-password'; Secret = 'F0E1D2C3B4A5968778695A4B3C2D1E0FF0E1D2C3'; Lt64 = $false; Password = 'fixture-master-pw'; Strip = @() },
    @{ Name = 'v1.5-format-lt64-on';           Secret = 'DEADBEEFCAFEBABE0011223344556677DEADBEEF'; Lt64 = $true;  Password = $null;              Strip = @('version') },
    @{ Name = 'v1.0-format';                   Secret = '13579BDF2468ACE013579BDF2468ACE013579BDF'; Lt64 = $false; Password = $null;              Strip = @('version', 'lt64') }
)

foreach ($f in $fixtures) {
    $secret = Hex $f.Secret
    $kdbx = Join-Path $OutDir ($f.Name + '.kdbx')
    $xml = Join-Path $OutDir ($f.Name + '.xml')
    Write-Database $kdbx $secret $f.Password ('Fixture ' + $f.Name)
    Write-Sidecar $xml $secret $f.Lt64
    if ($f.Strip.Count -gt 0) { Remove-Element $xml $f.Strip }
    "wrote $($f.Name)"
}

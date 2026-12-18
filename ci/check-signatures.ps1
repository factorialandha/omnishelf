# Fails the build unless every exe, dll and msi under the given folders (and inside any *-full.nupkg there)
# passes the same rule the app applies before installing an update (UpdatePackageCheck.IsTrustedSigner):
# ours = CN "IT Strategy LLC", issued by Azure Artifact Signing ("Microsoft ID Verified CS EOC CA 0x" or "… AOC CA 0x":
# Microsoft rotates our short-lived certificate between them),
# with our pinned identity-validation EKU (under 1.3.6.1.4.1.311.97.); or Microsoft's, chaining to a pinned root.
# A build that passes here can't be refused by users' copies, so updates never fail silently.
# With -List it only prints the files that would fail (one full path per line), for the gather step.
param([Parameter(Mandatory)][string[]]$Paths, [switch]$List)

$ErrorActionPreference = 'Stop'
$ourName = 'IT Strategy LLC'
$ourIssuerPattern = '^Microsoft ID Verified CS [AE]OC CA 0[1-9]$'
$ourEkuPrefix = '1.3.6.1.4.1.311.97.'
# Pinned from the first main build (run 1710), as in UpdatePackageCheck.OurEku.
$ourEku = '1.3.6.1.4.1.311.97.919550266.945114904.867508427.563734790'
$msRoots = @('3B1EFD3A66EA28B16697394703A72CA340A05BD5', '8F43288AD272F3103B6FB1428485EA3014C0BCFE')
$seenEkus = @{}

function Test-Trusted([string]$file) {
    $sig = Get-AuthenticodeSignature $file
    if ($sig.Status -ne 'Valid') { return "signature $($sig.Status)" }
    $cert = $sig.SignerCertificate
    $cn = $cert.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    $issuer = $cert.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $true)
    $ekus = @($cert.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] } |
        ForEach-Object { $_.EnhancedKeyUsages } | ForEach-Object { $_.Value })
    if ($cn -eq $ourName) {
        if ($issuer -cnotmatch $ourIssuerPattern) { return "ours but issued by '$issuer'" }
        $identity = @($ekus | Where-Object { $_.StartsWith($ourEkuPrefix) })
        if (-not $identity) { return "ours but no identity EKU" }
        $identity | ForEach-Object { $seenEkus[$_] = $true }
        if ($ekus -notcontains $ourEku) { return "ours but identity EKU $($identity -join ', ') isn't the pinned one" }
        return $null
    }
    $chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
    $chain.ChainPolicy.RevocationMode = 'NoCheck'
    [void]$chain.Build($cert)
    $root = $chain.ChainElements[$chain.ChainElements.Count - 1].Certificate.Thumbprint.ToUpperInvariant()
    if ($cn -eq 'Microsoft Corporation' -and $msRoots -contains $root) { return $null }
    return "signed by '$cn' (root $root), which isn't pinned"
}

$bad = 0
$files = New-Object System.Collections.Generic.List[string]
foreach ($p in $Paths) {
    Get-ChildItem $p -Recurse -Include *.exe, *.dll, *.msi -File | ForEach-Object { $files.Add($_.FullName) }
    foreach ($pkg in Get-ChildItem $p -Recurse -Filter *-full.nupkg -File) {
        $out = Join-Path ([System.IO.Path]::GetTempPath()) ("chk-" + [guid]::NewGuid().ToString('N'))
        Expand-Archive $pkg.FullName -DestinationPath $out
        Get-ChildItem $out -Recurse -Include *.exe, *.dll -File | ForEach-Object { $files.Add($_.FullName) }
    }
}
foreach ($f in $files) {
    $why = Test-Trusted $f
    if ($why -and $List) { Write-Output $f }
    elseif ($why) { Write-Output "::error::$f`: $why"; $bad++ }
}
if ($List) { exit 0 }
Write-Output "Checked $($files.Count) files."
Write-Output "Identity EKU(s) seen (pinned: $ourEku): $($seenEkus.Keys -join ', ')"
if ($files.Count -eq 0) { Write-Output "::error::Nothing to check"; exit 1 }
if ($bad) { exit 1 }

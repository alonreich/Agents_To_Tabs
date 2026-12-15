$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath 'compiled\Agents_To_Tabs.msi').Path
$signature = Get-AuthenticodeSignature -LiteralPath $path
$thumb = (Get-Content -LiteralPath 'ssl-certificate\thumbprint.txt' -Raw).Trim()
if ($thumb -notmatch '^[a-f0-9]{40}$' -or $signature.SignerCertificate.Thumbprint -ne $thumb -or !$signature.TimeStamperCertificate) { throw 'Missing or unexpected installer signer or timestamp' }
if ($signature.Status -ne 'Valid') {
    $cert = $signature.SignerCertificate
    $chain = New-Object Security.Cryptography.X509Certificates.X509Chain
    $chain.ChainPolicy.RevocationMode = 'NoCheck'
    $null = $chain.Build($cert)
    if ($signature.Status -ne 'UnknownError' -or $cert.Subject -ne $cert.Issuer -or $chain.ChainStatus.Count -ne 1 -or $chain.ChainStatus[0].Status -ne 'UntrustedRoot') { throw $signature.StatusMessage }
}
$db = (New-Object -ComObject WindowsInstaller.Installer).OpenDatabase($path,0)
$view = $db.OpenView("SELECT Value FROM Property WHERE Property='ProductVersion'")
$view.Execute()
if ($view.Fetch().StringData(1) -ne (Get-Content version.txt -Raw).Trim()) { throw 'Wrong MSI version' }

param([string]$PlinkPath = (Join-Path $PSScriptRoot 'plink.exe'))
$ErrorActionPreference = 'Stop'

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework C# compiler is required.'
}
$plink = (Resolve-Path -LiteralPath $PlinkPath).Path
$signature = Get-AuthenticodeSignature -LiteralPath $plink
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Simon Tatham(?:,|$)') {
    throw 'Use the signed PuTTY Plink executable from the official release.'
}

$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$app = Join-Path $dist 'SshOpiekun.exe'
$setup = Join-Path $dist 'run.exe'
$archive = Join-Path $dist 'Enkro-SSH-Windows.zip'
Push-Location $PSScriptRoot
try {
    & $compiler /nologo /target:winexe /codepage:65001 /win32icon:EnkroSSH.ico `
        /resource:EnkroSSH.ico,SSHOpiekun.ico /resource:EnkroSSH.Header.png,SSHOpiekun.Header.png "/out:$app" `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll /r:System.Web.Extensions.dll EnkroSSH.cs
    if ($LASTEXITCODE) { throw 'Application compilation failed.' }
    & $compiler /nologo /target:winexe /codepage:65001 /win32icon:EnkroSSH.ico `
        "/resource:$app,SshOpiekun.exe" "/resource:$plink,plink.exe" /resource:PuTTY-LICENCE.txt /resource:Warunki.txt `
        "/out:$setup" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll EnkroSSH.Setup.cs
    if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
    Compress-Archive -LiteralPath $setup,Instrukcja.txt,Warunki.txt,PuTTY-LICENCE.txt -DestinationPath $archive -Force
    Write-Output $archive
} finally {
    Pop-Location
}

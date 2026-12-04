# Creates the APK signing key and stores it as GitHub Actions secrets.
# Run once, in your own terminal: the password is typed by you and never written to disk.
# Keep the .jks file and the password safe: without them, updates of the installed app are impossible.
param(
    [string]$KeystorePath = "$env:USERPROFILE\Documents\detour-android.jks",
    [string]$Alias = "detour",
    [string]$Repo = "ParmesanY/Detour"
)
$ErrorActionPreference = "Stop"

if (Test-Path $KeystorePath) { throw "$KeystorePath already exists; not overwriting it." }

$sec = Read-Host "Keystore password (6+ chars)" -AsSecureString
$sec2 = Read-Host "Repeat the password" -AsSecureString
$plain = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
$plain2 = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec2))
if ($plain -ne $plain2) { throw "Passwords differ." }
if ($plain.Length -lt 6) { throw "Password is shorter than 6 characters." }

# PKCS12 keystores use one password for the store and the key.
& keytool -genkeypair -v -storetype PKCS12 -keystore $KeystorePath -alias $Alias `
    -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=Detour" `
    -storepass $plain -keypass $plain | Out-Null
if ($LASTEXITCODE -ne 0) { throw "keytool failed." }

$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($KeystorePath))
$b64 | gh secret set APP_KEYSTORE_BASE64 --repo $Repo
$plain | gh secret set APP_KEYSTORE_PASSWORD --repo $Repo
$plain | gh secret set APP_KEY_PASSWORD --repo $Repo
$Alias | gh secret set APP_KEYSTORE_ALIAS --repo $Repo
$plain = $null; $plain2 = $null

Write-Host "Done. Key: $KeystorePath. Back it up somewhere safe (not in the repo)."

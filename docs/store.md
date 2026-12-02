# NightShift on the Microsoft Store

The Store signs the package. The portable zips stay unsigned. `publish-release.ps1` is unchanged and still builds those zips and `update.json`.

## Once

1. Create a free individual account at [Partner Center](https://partner.microsoft.com/dashboard). An individual account is enough. There is no company or paid developer fee for this path.
2. Reserve the name **NightShift**. If that name is taken, reserve the closest name Partner Center accepts and use that exact string as `identityName` below.
3. Open the app's **Product identity**. Copy the package identity name, the publisher (`CN=...`), and the publisher display name into `msix.config.json` in the repo root. Leave the file's keys as they are.
4. Add a privacy policy page you control. NightShift talks to Twitch, Kick, YouTube, Gumroad and Ollama (the last one on the PC, when the user turns AI on). Say that on the page, and paste the page URL into the Store listing.
5. Complete the age rating questionnaire. NightShift is a desktop tool. It does not show user-generated content inside the app and it does not let people contact each other.

## Each release

1. Run `publish-release.ps1` as usual. That stages `dist\NightShift-Portable` (and the Pro stage when you build Pro).
2. On a PC with the Windows 10 SDK, run:

~~~powershell
.\tools\package-msix.ps1 -Stage dist\NightShift-Portable -Edition Free -Version 1.0.0
~~~

   Use the Pro stage, `-Edition Pro`, for the Pro package. The script writes `NightShift-<Edition>-<version>.msix` next to the stage. It does not sign it. If `makeappx.exe` is missing it says so and stops.
3. In Partner Center, upload that `.msix` to a new submission. The Store signs it.
4. Pro keeps Gumroad keys. A non-game app may use its own payments. The 14-day trial is unchanged, and **Buy Pro** still opens the Gumroad page.

## Try it on this PC

`tools\package-msix.ps1` only packs. Bitdefender quarantined a root `package-msix.ps1`, and Windows still refuses to create that path, so the script lives under `tools\`. `Add-AppxPackage` will not install that unsigned file. To sideload, make your own test certificate, put its subject in `msix.config.json` before packing, then sign the `.msix` yourself. Do not upload that signed file. The Store package keeps the Partner Center publisher.

Run these yourself. The password stays on your machine. Nothing in the repo stores it.

~~~powershell
$cert = New-SelfSignedCertificate -Type Custom -Subject "CN=NightShift Test" -KeyUsage DigitalSignature -FriendlyName "NightShift Test" -CertStoreLocation "Cert:\CurrentUser\My" -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3")
$cer = Join-Path $env:TEMP "NightShift-Test.cer"
$pfx = Join-Path $env:TEMP "NightShift-Test.pfx"
Export-Certificate -Cert $cert -FilePath $cer
$password = Read-Host "pfx password" -AsSecureString
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $password
~~~

Set `publisher` in `msix.config.json` to the certificate subject (`CN=NightShift Test`) and `publisherDisplayName` to `NightShift Test`. Pack, then sign. `signtool.exe` is next to `makeappx.exe` in the Windows SDK.

~~~powershell
.\tools\package-msix.ps1 -Stage dist\NightShift-Portable -Edition Free -Version 1.1.0
signtool sign /fd SHA256 /f $env:TEMP\NightShift-Test.pfx dist\NightShift-Free-1.1.0.msix
Import-Certificate -FilePath $env:TEMP\NightShift-Test.cer -CertStoreLocation Cert:\CurrentUser\TrustedPeople
Add-AppxPackage .\dist\NightShift-Free-1.1.0.msix
~~~

`signtool` asks for the pfx password. Uninstall with `Get-AppxPackage *NightShift* | Remove-AppxPackage`. Put the Partner Center publisher back into `msix.config.json` before the next Store pack.

# Setting up the driver

VirtualSerialMaster makes its virtual COM ports with the open-source
[virtual-com](https://github.com/vcns/virtual-com) driver. You set it up once per PC.

## Before you start

Windows only installs a driver that is signed by someone it trusts. virtual-com doesn't have a publicly trusted
signature yet, and compiling it yourself doesn't change that. The setup script gets around this on your PC only:

1. It downloads virtual-com 1.0.3 from its GitHub releases and checks that it is exactly the expected file.
2. It makes a certificate on your PC, signs the driver with it, and deletes the certificate's private key.
3. It adds the certificate to the ones Windows trusts, for everyone who uses the PC.
4. It installs the driver.

**What that means for you.** Software signed with a trusted certificate is accepted by Windows as coming from a known
publisher. That is why the script deletes the private key straight away: without it, nobody can sign anything more with
this certificate. Every PC makes its own. Never trust a certificate that somebody else sends you for this, and don't run
the script on a PC that isn't yours to change.

You don't need to turn off Secure Boot or turn on test signing. The driver runs in user mode, outside the Windows kernel.

**Tested on** Windows 11 with Secure Boot on. Not tested yet: Windows 10, and PCs with Memory Integrity or Smart App
Control on. Smart App Control may block the programs, because they aren't signed. ARM PCs aren't supported.

## Set it up

1. Right-click the Start button and choose **Terminal (Admin)** or **Windows PowerShell (Admin)**.
2. Go to the VirtualSerialMaster folder and start the script:

       cd "$HOME\Downloads\VirtualSerialMaster"
       powershell -ExecutionPolicy Bypass -File driver\Install-Driver.ps1

3. Read what it says and type `yes`.

If something fails, the script removes the certificate again and tells you what went wrong.

If you built the driver yourself, add `-Package` and the folder with your `vcnsvcom.dll` and `vcnsvcom.inf`.

## Remove it

Choose **Exit and stop sharing** in VirtualSerialMaster, close the programs that use its ports, and run this as
administrator:

    powershell -ExecutionPolicy Bypass -File driver\Remove-Driver.ps1

It removes every virtual port, the driver and the certificate. Your saved radios stay in
`%AppData%\VirtualSerialMaster`; delete that folder if you don't want them.

### By hand

1. In Device Manager, under **Ports**, uninstall each **VCNS Virtual COM Port**.
2. Run `pnputil /enum-drivers`, find the entry whose original name is `vcnsvcom.inf`, and run
   `pnputil /delete-driver oemNN.inf /uninstall` with its published name.
3. Run `certlm.msc` and delete **VirtualSerialMaster driver signing (this PC only)** from **Trusted Root Certification
   Authorities** and **Trusted Publishers**.

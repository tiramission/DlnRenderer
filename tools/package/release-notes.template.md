## DlnRenderer {{VERSION}}

{{CHANGELOG}}

---

### Install

A DLNA media renderer for Windows 10/11 (x64), distributed as a **per-user MSIX package**:
installing needs no administrator rights.

The package is signed, so Windows can install it, but with a **development certificate** rather than
one from a CA. Trust it once, as administrator:

```powershell
Import-Certificate -FilePath DlnRenderer-dev.cer -CertStoreLocation Cert:\LocalMachine\Root
```

**Read this before trusting it.** The private key for that certificate is committed in the public
repository, so anyone can produce a package Windows labels `CN=AppPublisher`. Trusting it is what
lets Windows install the package; it does **not** prove the package came from this project.
`SHA256SUMS-assets.txt` in this release is what proves that.

The certificate is stable across releases on purpose, so you only trust it once and future upgrades
keep working.

Then install without elevation:

```powershell
Add-AppxPackage -Path DlnRenderer-{{VERSION}}-win-x64.msix
```

### First run: allow discovery

Windows does not let a package create inbound firewall rules on its own, and a DLNA renderer that
cannot be discovered looks exactly like one that is broken. On first launch, if the app reports that
discovery is blocked, open **Settings → Network & discovery** and press **Allow discovery**: one UAC
prompt, after which any control point on your network can see this machine. The rules only apply to
private and domain networks, never to public ones.

### Upgrading from an older version

**Restart the background service after upgrading.** The windowed app and the background service are
two separate executables, and they must be the same build. An older service ignores message fields it
does not know about and refuses a newer protocol version, which shows up as a problem that was
supposedly fixed coming back, or as a cast behaving differently from what the release notes say.

After upgrading, open Settings in the app and use **Restart background service** — or simply quit the
app and start it again. If the two builds disagree, the app says so in its status bar. An MSIX upgrade
cannot stop a running process, so this is a manual step: an old service left running is why a fresh
UI can appear to be broken.

Two refusals are by design, not defects: reinstalling the **same** version is rejected
(`0x80073CFB`), and installing an **older** version over a newer one is rejected (`0x80073D06`).

### Requirements

- Windows 10 1809 (build 17763) or later, x64. Only Windows 11 has been tested.
- .NET 10 desktop runtime.
- Windows App Runtime 2.5.1 or later. The package declares this dependency, so a machine without it
  fails at install rather than crashing on first launch.

### Verify

Every asset is listed below and in `SHA256SUMS-assets.txt`. To check a downloaded file:

```powershell
Get-FileHash -Algorithm SHA256 -Path .\DlnRenderer-{{VERSION}}-win-x64.msix
```

```
{{SUMS}}
```

### License

DlnRenderer is **GPL-2.0-or-later**. libmpv, the mpv library that does the playback, is a GPL
build and is included. The license texts and the third-party notices are inside the package, and
they name how to obtain the corresponding source.

### Not yet verified

Real control-point interoperability of this build, Windows 10, ARM64, and a CA-signed certificate.
[`docs/testing.md`](https://github.com/tiramission/DlnRenderer/blob/main/docs/testing.md) records
exactly what was and was not tested.

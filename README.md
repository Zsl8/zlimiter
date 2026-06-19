# ZLimiter

**Per-application network monitoring and bandwidth limiting for Windows.**

ZLimiter shows you which programs are using the internet and lets you cap each one's
download/upload speed independently — without throttling your whole PC. It's conceptually
similar to NetLimiter, with its own UI and architecture.

Real traffic shaping is done through the **Windows Filtering Platform** via the
vendor-signed **WinDivert** driver — not a faked limiter. Built with **C# / .NET 8 / WPF**.

It ships as **one self-contained installer** (`ZLimiterSetup.exe`) that bundles the .NET
runtime, the desktop app, the background service, and the WinDivert driver. **End users
install nothing else.**

> **Disclaimer.** ZLimiter is a local network-control utility. It requires Administrator
> rights because per-application traffic filtering relies on a Windows kernel driver and a
> background service, both of which need elevation. It controls **only your own machine's
> network traffic**, collects no data by default, and is provided **as-is, without warranty**.

---

## Screenshots

> _Screenshots coming soon._
>
> Drop images into a `docs/screenshots/` folder and reference them here, for example:
>
> <!--
> | Dashboard | Rules | Settings |
> |---|---|---|
> | ![Dashboard](docs/screenshots/dashboard.png) | ![Rules](docs/screenshots/rules.png) | ![Settings](docs/screenshots/settings.png) |
> -->

---

## Features

- **Live dashboard** of processes with real-time network activity (icon, name, PID,
  download/upload speed, totals). Active processes are highlighted.
- **Per-process limits** — set a download cap, an upload cap (KB/s or MB/s), toggle
  enable/disable, mark *unlimited*, or **block all traffic**. Limits apply **only to the
  chosen process**, never the whole machine.
- **Rules** that persist across restarts — review, pause/resume, edit, or delete saved limits.
- **Schedules** — apply rules only during chosen time windows.
- **Filters** — match traffic by domain or network criteria (best-effort; see notes below).
- **Statistics & connection history** with optional GeoIP location for public IPs.
- **Settings** — start with Windows, minimize to tray, start minimized, dark/light theme,
  global hotkeys, reset rules.
- **Dark mode by default**, clean modern WPF UI, system-tray support.
- Privileged work runs in a **background service**; the window runs as a normal user, so
  limits keep enforcing even when the window is closed.

---

## Installation (for normal users)

1. Open the **[Releases](../../releases)** page and download **`ZLimiterSetup.exe`** from the
   latest release.
2. **Run it** and approve the Windows **UAC (admin) prompt**.
3. Accept the license, pick an install folder (or keep the default), and optionally tick
   *desktop shortcut* / *start with Windows*.
4. Finish. The background engine installs and starts automatically — launch ZLimiter from the
   Start menu and it works immediately.

You do **not** need to manually install **.NET, Inno Setup, WinDivert, drivers, services, or
any other tool** — everything is bundled inside the single installer.

---

## Requirements

**To run ZLimiter (users):**

- Windows 10 (version 1809 / build 17763 or newer) or Windows 11, **64-bit**.
- Administrator rights to install (one UAC prompt).

**To build from source (developers):**

- Windows 10/11 64-bit (the build only runs on Windows — WPF + kernel driver).
- **.NET 8 SDK** — or just use `build-release.bat`, which installs it automatically.
- Optionally **Visual Studio 2022** (17.8+) with the *.NET desktop development* workload for
  editing/debugging.
- Internet access on first build (to fetch the .NET SDK, a portable Inno Setup, and WinDivert).

---

## Build from source (for developers)

ZLimiter is a **WPF + kernel-driver Windows app**, so the installer can only be **compiled on
Windows**. Both paths below produce **`dist\ZLimiterSetup.exe`** and **auto-install their own
build tools** (.NET SDK, a portable Inno Setup, WinDivert) — you install nothing by hand.

### Path A — one double-click on a Windows PC

1. Clone or copy this repo to a Windows 10/11 machine.
2. **Double-click `build-release.bat`** and approve the UAC prompt.
3. It fetches the **.NET 8 SDK**, a **portable Inno Setup 6** (into `tools\innosetup`), and
   **WinDivert 2.2** (into `native\`), does a self-contained publish, and compiles the installer.

On success it prints: `Release installer created: dist/ZLimiterSetup.exe`

> The final installer always lands at **`dist\ZLimiterSetup.exe`**.

If you already have the .NET SDK and Inno Setup installed and want the bare build steps without
the bootstrapping, run `scripts\build-installer.cmd` (publish + compile only).

### Path B — build in the cloud (no local Windows, no local tools)

1. Push the repo to GitHub.
2. Open **Actions → "Build Windows Installer" → Run workflow** (or push a `v*` tag).
3. A Microsoft-hosted Windows runner builds it and uploads **`ZLimiterSetup.exe`** as a
   downloadable artifact (and attaches it to the Release when triggered by a `v*` tag).

### Editing / debugging in Visual Studio

Open `ZLimiter.sln`, set the platform to **x64**, and Build Solution. To run, you need the
**engine** (elevated) plus the **UI**:

- **Dev console engine:** run `scripts\run-engine-dev.cmd` as administrator, then start `ZLimiter.UI`.
- **Installed service:** run `scripts\install-service.cmd` as administrator, then start the UI
  (`scripts\uninstall-service.cmd` removes it).
- **Let the UI start it:** launch the UI first; if the engine isn't running, it shows a banner
  with a **Start engine** button that elevates the engine via one UAC prompt.

### Versioning

The version lives in two places — **keep them in sync**:

- `Directory.Build.props` → `<Version>` (assemblies)
- `installer\zlimiter.iss` → `#define AppVersion` (installer + `dist` filename)

---

## What's inside the installer

The single `ZLimiterSetup.exe` installs or auto-configures everything the app needs:

| Component | Behavior |
|---|---|
| **.NET 8 runtime** | Bundled (self-contained publish) — no separate install. |
| **ZLimiter UI** | Installed to `Program Files\ZLimiter`; runs as a normal user. |
| **ZLimiter service** | Registered `start=auto` and started; runs as `LocalSystem`. |
| **WinDivert driver** | Driver + DLL bundled; the driver self-registers on first use. |
| **Shortcuts** | Start-menu always; desktop + "start with Windows" optional. |
| **Elevation** | `PrivilegesRequired=admin` → one UAC prompt. |
| **Uninstaller** | Clean removal of the service, driver, files, and shortcuts. |

---

## Service & driver explanation

- **The engine runs as a Windows service** (`ZLimiterService`, shown in *services.msc*). ETW
  kernel sessions and loading the WinDivert driver both require Administrator, so the service
  runs elevated as `LocalSystem`.
- **The UI does *not* need admin.** It runs `asInvoker` (normal user) and talks to the service
  over a local, ACL'd named pipe — intentional least-privilege design.
- **WinDivert is a vendor-signed driver.** It loads on stock Windows 10/11 x64 — you do **not**
  need to disable Secure Boot or enable test-signing.
- **Without WinDivert**, the app still runs and **monitors** traffic; the engine reports
  "shaping unavailable" and enforces no caps until the driver files are present.

**How limiting works:** each tick the engine maps active local ports to their owning PID. A
process with a rule has its captured packets run through a **token bucket** (one per direction),
re-injecting packets only as tokens (bytes) accrue at the configured rate — so throughput
converges on the cap. Untargeted traffic passes through immediately, so **only the selected
process is affected**. Shaping runs in user space (small per-packet CPU cost). A rule matches by
**executable path**, so it covers every instance of that program.

**Filters notes:** domain filters are best-effort. A domain can map to many rotating CDN IPs (a
snapshot may miss some), wildcards (`*.x`) resolve via the apex only, and encrypted traffic
(DoH / encrypted SNI) may not expose a hostname at all.

---

## Remote Administration & Developer API

Both are **optional, disabled by default, and token-protected.**

### Developer API (local)

A REST API for local scripting. **Off by default**, listens on **127.0.0.1 only**, and every
request requires a bearer token. Enable it under **Security → Developer API**: set a port, click
*Generate new token* (copy it — shown once), then *Save*. Send `Authorization: Bearer <token>`
on every request; an invalid/missing token returns `401`.

| Method & path | Purpose |
|---|---|
| `GET /api/v1/traffic` | Global + per-app live traffic snapshot |
| `GET /api/v1/apps` | List processes |
| `GET /api/v1/rules` | List rules |
| `POST /api/v1/rules` | Create / edit / enable-disable a rule (LimitRule JSON) |
| `POST /api/v1/rules/remove` | Delete a rule (`{"executablePath":"..."}`) |
| `POST /api/v1/rules/reset` | Delete all rules |
| `GET /api/v1/stats` | Statistics summary (totals + top apps) |
| `GET /api/v1/connections` | Connection history |
| `GET /api/v1/events` | Connection log |

```bash
# List rules
curl -H "Authorization: Bearer TOKEN" http://127.0.0.1:48780/api/v1/rules

# Limit an app to 1 MB/s down
curl -X POST -H "Authorization: Bearer TOKEN" -H "Content-Type: application/json" \
  -d '{"executablePath":"C:\\app.exe","name":"App","type":"Limit","downloadLimitBytesPerSec":1048576,"enabled":true}' \
  http://127.0.0.1:48780/api/v1/rules
```

### Remote Administration

To control the engine from **another machine**, enable **Security → Remote administration**
(off by default). It is token-protected and bound to the address/port you choose. Leave it
disabled unless you specifically need remote control, and prefer a trusted LAN/VPN.

---

## Safety & privacy

ZLimiter is designed to be the **opposite of a hidden network tool**:

- **Local only.** ZLimiter monitors and controls **your own machine's** network traffic. It
  does **not** collect or upload your data, and has **no telemetry**, by default.
- **User-controlled.** Limits apply only to processes you explicitly choose.
- **Visible.** The service appears in *services.msc* and the driver in *Device Manager* —
  nothing is hidden.
- **Non-invasive.** Packet **contents** are never inspected, stored, or modified — only packet
  *timing* is changed to enforce a rate.
- **Admin rights are required only** because per-application network filtering needs a kernel
  driver and a system service, both of which Windows requires elevation to install and run.

**Optional external integrations** (all off by default, all user-controlled):

- **GeoIP location** (Settings → Location) — shows country/city for **public** remote IPs using
  the free ip-api.com service. Results are cached locally so each address is sent at most once;
  private and loopback addresses are never sent anywhere.
- **VirusTotal lookups** — optional reputation checks for executables; require your own API key
  and only run when you enable them.
- **Remote Administration / Developer API** — see above; disabled and token-gated.

**Reporting a security issue:** please report vulnerabilities privately via this repository's
**Security → Report a vulnerability** (GitHub Security Advisories) rather than a public issue,
so a fix can be prepared before disclosure.

---

## Uninstall

Use **Settings → Apps → ZLimiter → Uninstall** (or the Start-menu uninstaller). The uninstaller:

1. Stops and deletes the `ZLimiterService` engine service.
2. Stops and removes the **WinDivert** driver and kills any running engine/UI.
3. Removes program files and shortcuts (any locked file is cleared on the next reboot).
4. Asks whether to also delete your saved rules/settings in `C:\ProgramData\ZLimiter`.

Upgrades/reinstalls are handled cleanly: the installer stops the service and unloads the driver
before replacing files, so you won't hit "access denied / skip this file" errors. If the driver
is somehow still locked, the new `.sys` is swapped on the next reboot and you're told a restart
is needed — normal upgrades never force one.

---

## Troubleshooting

| Symptom | Fix |
|---|---|
| Banner: "Engine not running" | Start the engine (it must be elevated) or click **Start engine**. |
| Banner: "Limiting unavailable / WinDivert.dll not found" | Ensure `WinDivert.dll` + `WinDivert64.sys` sit next to `ZLimiter.Service.exe` (installer does this automatically). |
| Speeds show but limits do nothing | WinDivert isn't loaded, or the rule's **Enable limit** is off / **Unlimited** is checked. |
| `sc start` fails (dev) | Run the install script **as administrator**; confirm the `.exe` path exists. |
| Title bar not dark on old Windows | The immersive dark title bar needs Win10 1809+; the rest of the UI is themed regardless. |
| Installer build can't fetch WinDivert | Build via **GitHub Actions** (Path B), or place the files in `native\` manually and re-run. |

---

## Creating a GitHub Release (maintainers)

1. Bump the version in **`Directory.Build.props`** (`<Version>`) **and**
   **`installer\zlimiter.iss`** (`#define AppVersion`) — keep them identical.
2. Commit and push.
3. Tag and push the tag:
   ```bash
   git tag v1.0.0
   git push origin v1.0.0
   ```
4. The **Build Windows Installer** workflow runs on the `v*` tag, builds
   `ZLimiterSetup.exe` on a Windows runner, and **attaches it to the GitHub Release
   automatically**.
5. Alternatively, build locally with `build-release.bat` and upload `dist\ZLimiterSetup.exe`
   to a release manually.

Each release should contain **one** download for end users: **`ZLimiterSetup.exe`**.

---

## Project structure

```
ZLimiter.sln                 solution (3 projects, x64)
Directory.Build.props        central version + product metadata
.gitignore                   excludes build/publish/installer output, tools, secrets
LICENSE.txt                  shown on the installer license page
README.md                    this file
build-release.bat            ONE-CLICK: auto-installs tools + builds the installer
build-release.ps1            bootstrapping build logic (called by the .bat)
.github/workflows/
  build-installer.yml        cloud build -> ZLimiterSetup.exe artifact / release asset
assets/
  logo-final.png             branding asset
installer/
  zlimiter.iss               Inno Setup script (builds the .exe installer)
native/
  PUT_WINDIVERT_FILES_HERE.txt   placeholder; WinDivert.dll/.sys are fetched at build time
scripts/
  publish.cmd                self-contained x64 publish (UI+Service -> publish\app)
  build-installer.cmd        publish + compile installer -> dist\
  install-service.cmd        (dev) register the engine as a Windows service
  uninstall-service.cmd      (dev) remove the service
  run-engine-dev.cmd         (dev) run the engine in a console
src/
  ZLimiter.Core/             shared library: models, IPC, native interop, token bucket, stores
  ZLimiter.Service/          privileged engine (.NET Worker): ETW monitor + WinDivert shaper + IPC
  ZLimiter.UI/               WPF client: dashboard, rules, filters, stats, settings, tray
```

Generated/downloaded folders — `bin/`, `obj/`, `publish/`, `dist/`, `tools/`, and the WinDivert
binaries in `native/` — are git-ignored and recreated by the build.

---

## License & attribution

ZLimiter's own source is provided as-is for you to build and modify — see `LICENSE.txt`.
**WinDivert** is a third-party component under its own license; review it on the
[WinDivert site](https://reqrypt.org/windivert.html) before redistributing.

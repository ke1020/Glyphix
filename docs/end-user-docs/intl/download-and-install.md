# Download and Install

Applies to the **international build of Glyphix** (Windows / macOS / Linux). The international build defaults to English, downloads resources directly from Hugging Face and GitHub, and its website is <https://www.xkpro.dev>.

- The application ships without the large OCR models. You install them in-app on first use — see [Models and Runtimes](resources.md).
- Menu names in this guide follow the English UI; screenshots and wording may differ slightly between releases. This document is based on 0.1.0.

---

## 1. System requirements

| Item | Requirement |
|---|---|
| Windows | Windows 10 1809 or later / Windows 11, x64 or arm64 (arm64 requires a matching runtime package; see below) |
| macOS | macOS 13 Ventura or later, Apple Silicon and Intel |
| Linux | Ubuntu 22.04+ / Fedora 38+ or another glibc 2.35+ distribution, x64 or arm64, X11 or Wayland |
| Memory | 8 GB recommended; PP-OCRv6 alone runs in 2 GB; see [Models and Runtimes](resources.md) for VLM tiers |
| Disk | ~300 MB for the app, plus 0.1–4 GB for models and runtimes |
| Display | 1280×800 or larger |

Optional components (not required for recognition):

- Windows: WebView2 Runtime, used only by the HTML result view. Included in Windows 11; Windows 10 may need it installed.
- Linux: WebKitGTK 4.1 / 4.0 for the same reason. If missing, the HTML view falls back to a notice.

> 32-bit systems are not supported. Windows 7/8 and macOS 12 or earlier are untested. ARM machines can run PP-OCRv6; the llama.cpp runtimes in the official manifest are x64-only, so ARM users need to import a matching package.

---

## 2. Get the package

Download from the project download page:

- Download page: <https://www.xkpro.dev/apps/glyphix/docs/downloads>
- File names include platform and architecture, e.g. `Glyphix-0.1.0-win-x64.zip`, `Glyphix-0.1.0-macos-arm64.dmg`, `glyphix_0.1.0_amd64.deb`. Use the files actually published for your release.
- Each release ships a `SHA256SUMS` file. Verify after downloading:

```powershell
# Windows PowerShell
Get-FileHash .\Glyphix-0.1.0-win-x64.zip -Algorithm SHA256
```

```bash
# macOS
shasum -a 256 Glyphix-0.1.0-macos-arm64.dmg

# Linux
sha256sum glyphix_0.1.0_amd64.deb
```

If the hash differs, download again before troubleshooting anything else.

---

## 3. Windows

The Windows build is a **portable ZIP**: no installer, no registry writes, no administrator rights.

1. Extract to a normal folder, e.g. `D:\Apps\Glyphix`.
   - Avoid `C:\Program Files`: when the folder is not writable, the app moves its data to `%AppData%` / `%LocalAppData%`, which makes upgrades and migration more cumbersome.
2. Run `Glyphix.exe`.
3. If SmartScreen shows “Windows protected your PC”, choose **More info → Run anyway**. The build is not commercially code-signed.
4. To start with Windows, place a shortcut in `shell:startup` (press Win+R, type `shell:startup`).

Upgrading: quit the app, extract the new ZIP over the same folder (or move the `models` folder into the new one). Models and runtimes live inside the app folder by default, so they survive upgrades.

---

## 4. macOS

1. Open the `.dmg` and drag `Glyphix.app` into **Applications**.
2. If macOS reports that the developer cannot be verified, go to **System Settings → Privacy & Security → Open Anyway**, or right-click the app and choose **Open**.
3. If Gatekeeper still blocks it (common after transferring through cloud storage), run:

```bash
xattr -dr com.apple.quarantine /Applications/Glyphix.app
```

4. Use the package that matches your architecture; Intel and Apple Silicon builds are not interchangeable.

> An unnotarized build always requires one manual approval. Glyphix does not ask for Accessibility, Screen Recording, or other sensitive permissions.

---

## 5. Linux

Pick one package:

| Package | Install | Notes |
|---|---|---|
| AppImage | `chmod +x Glyphix-*.AppImage`, then run | Needs FUSE 2: on Ubuntu 22.04 install `libfuse2` |
| deb | `sudo apt install ./glyphix_0.1.0_amd64.deb` | Dependencies resolved automatically |
| tar.gz | Extract and run `Glyphix` | Same as the Windows portable layout |

- If the HTML result view reports missing WebKitGTK, install `libwebkit2gtk-4.1-0` (package name varies by distribution) and restart.
- The tray icon depends on StatusNotifier support (GNOME needs an extension). Without a tray, closing the window quits the app.

---

## 6. First run and model setup

The sidebar contains **Batch**, **Engines**, **Logs**, **Settings**, and **About**. An **Online Models** entry appears only when the build enables AI proofreading.

Prepare models once (details in [Models and Runtimes](resources.md)):

1. Open **Engines** and check the **Shared runtime** section.
   - PP-OCRv6 needs no runtime.
   - MiniCPM-OCR / PaddleOCR-VL / Xiaomi-OCR need the llama.cpp runtime. Bundled builds usually include the CPU runtime; if it shows as not installed, click **Install runtime**.
2. Select an engine on the left, pick a tier such as `Q4_K_M` on the right, then click **Install**.
   - Start with **PP-OCRv6 Small** (about 31 MB) if you just want to try the app.
3. For layout analysis (tables, columns, reading order), also install **PP-DocLayoutV3** (about 125 MB).
4. Go to **Batch**, drop files in, and start recognition.

Slow or failed downloads, proxies, and offline packages are covered in [Models and Runtimes](resources.md) and [FAQ](faq.md).

---

## 7. Updates

- **Settings → Update** shows the current version, the **Check for updates on startup** switch, and a **Check now** button.
- When a newer version is found, the status line shows its version and a **Download** button opens the package URL in your browser.
- This release only **notifies and links**; it does not replace the application folder automatically. Upgrade like a first install: quit, replace the folder, start again.
- The international and China builds currently share one manifest, so both report the same version.
- A failed check never blocks the app; an undeployed manifest or offline network only produces a “check failed” message.

---

## 8. Uninstall and cleanup

Application files and user data are separate:

| Location | Contents |
|---|---|
| App folder | Program, `models`, `runtimes`, bundled resources |
| `%AppData%\Glyphix` (Windows) | `settings.json`, task logs |
| `%LocalAppData%\Glyphix` (Windows) | Data and logs when the app folder is not writable, crash dumps |
| `~/Library/Application Support/Glyphix` (macOS) | Settings, models, logs when no custom folder is used |
| `~/Library/Caches/Glyphix`, `~/Library/Logs/Glyphix` (macOS) | Cache and logs |
| `$XDG_DATA_HOME/glyphix` (Linux, default `~/.local/share/glyphix`) | Settings, models, logs |

- To reclaim disk space only, uninstall unused tiers in **Engines** rather than deleting files by hand.
- To remove everything: delete the app folder plus the user data folders above.
- If `GLYPHIX_HOME` is set, all data lives under that folder; deleting it is enough.
- API keys are stored in the OS credential store (Windows Credential Manager / macOS Keychain / Linux Secret Service). Remove the `Glyphix` entries there after uninstalling.

---

## 9. International vs. China build

| Item | International | China |
|---|---|---|
| Website | xkpro.dev | xkpro.top |
| Default UI language | English (Chinese and Japanese available) | Simplified Chinese (English and Japanese available) |
| Resource source | Hugging Face and GitHub directly | Domestic mirror (hf-mirror) first, official sources as fallback |
| Donations | Ko-fi, Buy Me a Coffee | WeChat Pay, Alipay |
| Engines, models, licenses | Identical | Identical |

The two builds are functionally identical but not interchangeable. Users of the China build should read the Chinese documentation under `docs/end-user-docs/cn/`.
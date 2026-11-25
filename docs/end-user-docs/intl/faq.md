# FAQ

Applies to the **international build of Glyphix**. Check the version on the **About** page and your OS first; also see the [User Guide](usage.md) and [Models and Runtimes](resources.md).

---

## Installation and startup

**Nothing happens when I double-click / the window flashes and closes**
On Windows, check SmartScreen and antivirus first — the build is unsigned and often flagged. Add the app folder to your allowlist, then launch `Glyphix.exe` from a terminal to see the output. If it still fails, open **Settings → Storage → Open log folder** and read the startup log. On macOS, run `xattr -dr com.apple.quarantine /Applications/Glyphix.app`, then open the app.

**“Developer cannot be verified” / “Windows protected your PC”**
Expected. On macOS use **System Settings → Privacy & Security → Open Anyway**, or right-click the icon and choose **Open**. On Windows choose **More info → Run anyway**. Glyphix never asks for administrator rights.

**The AppImage will not start on Linux**
Run `chmod +x Glyphix-*.AppImage` first. If it reports a missing FUSE, install `libfuse2` (Ubuntu 22.04) or use the deb / tar.gz package.

**The window is blank, or the HTML view shows a notice**
WebView2 (Windows) or WebKitGTK (Linux) is missing. Install the Microsoft WebView2 Runtime or `libwebkit2gtk-4.1-0`, then restart. Only HTML preview is affected; recognition and export work without it.

**Closing the window makes the app disappear**
If a system tray is available, closing the window moves Glyphix to the tray; use **Quit** in the tray menu to exit. Without a tray, closing quits the app. This is intended behavior.

**Can I open two windows?**
No. Glyphix is single-instance; launching it again focuses the existing window.

---

## Recognition quality

**Text is out of order or paragraphs are merged**
Make sure PP-DocLayoutV3 is installed and **Preserve layout** is on. If the order is still wrong, use **Click-to-order** in the **Source image** view to set the reading order manually.

**Tables or formulas come out incomplete**
PP-OCRv6 only detects and recognises text; it has no table model. Install PaddleOCR-VL (better on tables and formulas) and enable layout analysis. Keep scans at 200–300 DPI and deskew tilted pages first.

**Many typos on small or dense text**
Try PP-OCRv6 Medium or a higher VLM tier, lower the **Text-box confidence** threshold slightly, and check that the image was not heavily compressed.

**English, Japanese, or Korean text is poor**
With **Auto**, the language may be guessed incorrectly. Pick English, Japanese, or Korean explicitly; keep **Auto** for mixed Chinese/English. VLM engines handle mixed scripts better.

**Some PDF pages produce no result**
Check the page range override (for example `1-8`), whether the PDF is encrypted, and whether the page is blank. Encrypted PDFs must be decrypted first.

**Why are some blocks marked “uncertain”?**
That flag comes from AI proofreading and asks for review; it is not an error. Turn the task's AI proofread switch off if you do not need it.

**I removed a bundled model — how do I restore it?**
Click **Install** on that tier in **Engines**. Removing a bundled model only stops it from being installed automatically on the next launch.

---

## Performance and resources

**Recognition is slow**
VLM engines are inherently slow on CPU. Install a GPU runtime (CUDA for NVIDIA, Vulkan otherwise), pick a smaller tier (Q4 is fastest), keep concurrency at 1–2, and disable **Preserve layout** to skip the extra layout pass.

**High memory use / the process gets killed**
Q8 and F16 tiers need 8–16 GB. Switch to Q4_K_M, set concurrency to 1, and avoid opening very large PDFs at the same time. 32-bit systems are unsupported.

**I have a GPU, but it is not used**
The runtime defaults to CPU. Open **Shared runtime → Select variant**, choose CUDA / Vulkan / ROCm, and reinstall with the correct drivers and libraries. The task log then reports the backend. Missing libraries make the engine fail and are named in the log.

**“Shared runtime” says there is no package for this platform**
The official manifest has no build for it yet (currently arm64 and some macOS versions). Import a matching runtime package. If none exists, use PP-OCRv6, which does not need the runtime.

**How high can concurrency go?**
The UI caps it at 1–3. Higher values use more memory; use 1 for VLM engines and 2–3 for PP-OCRv6.

---

## Downloads and proxies

**Model downloads are slow or fail**
The international build downloads directly from Hugging Face and GitHub; if your network blocks or throttles them, configure an HTTP proxy in **Settings → Proxy** and retry. Otherwise import an offline package exported on another machine. Re-clicking **Install** reuses already downloaded files.

**The proxy does not seem to work**
Only HTTP proxies are supported; system proxy settings and SOCKS are ignored. Enter host and port separately, without `http://`. Verify the proxy itself with `curl -x http://127.0.0.1:7890 -I https://huggingface.co`. When the address is invalid, Glyphix connects directly and shows a validation error below the fields.

**Verification failed / the package looks corrupted**
Usually a partial download, a rewriting middlebox, or insufficient disk space. Free at least twice the model size and retry; if it keeps failing, change networks or use an offline package.

**Importing a package says it targets another platform**
Runtime packages are bound to an OS and architecture (Windows / macOS / Linux, x64 / arm64). Ask for the matching package. Model packages are platform-independent.

**Can I drop a `.gguf` file into the models folder?**
No. Glyphix only loads packages that carry a manifest; loose weights are ignored.

---

## AI proofreading

**There is no “Online Models” entry**
Online proofreading is disabled in this release. It is optional and does not affect recognition or export.

**401 / 403**
The API key is invalid, expired, or lacks permission. Paste it again, click **Save key**, then **Test connection**; make sure the preset matches the endpoint.

**404 / model not found**
Wrong base URL or model name. Base URLs usually end with `/v1` (for example `https://api.deepseek.com/v1`); use the model identifier from the provider's documentation.

**429 / timeouts**
Rate limiting or a slow network. Lower the concurrency cap, raise the timeout, or use a faster model. You can also finish recognition first and proofread afterwards.

**Does proofreading upload my document?**
Yes. When the task switch is on, block text is sent to the active endpoint. Local Ollama keeps it on your machine. Do not enable it for confidential documents unless you control the endpoint.

**Will a proofreading failure lose my result?**
No. The recognised text is kept and a warning is attached.

**Where is the API key stored?**
In the OS credential store (Windows Credential Manager / macOS Keychain / Linux Secret Service). It is never displayed. If saving fails, it remains valid only for the current session.

---

## Data, privacy, and licensing

**Is recognition local?**
Yes. Glyphix does not access the network during recognition, apart from explicitly enabled AI proofreading and resource downloads. There is no telemetry.

**Where are settings, models, and logs?**
Models and runtimes live in the app folder (or under `GLYPHIX_HOME`); settings and logs live in the per-user data folders described in section 8 of [Download and Install](download-and-install.md).

**How do I remove all leftovers?**
Delete the app folder, the user data folders (`%AppData%\Glyphix`, `%LocalAppData%\Glyphix`, or their macOS/Linux equivalents), and the `Glyphix` entries in the OS credential store.

**What license applies?**
The application is Apache-2.0. Third-party components are listed in `THIRD-PARTY-NOTICES.md` and `licenses/`. Model weights are published by their authors under Apache-2.0; verify upstream terms before commercial use.

---

## Updates

**“Check now” reports a failure**
The manifest may not be deployed, the network may be blocked, or the proxy may reject the request. Retry later; the current version keeps working.

**How do I upgrade after a new version is found?**
Click **Download** to open the package URL, quit the app, and replace the application folder as for a first install. Models can be kept. The app does not overwrite itself.

**Does disabling “check on startup” stop all network access?**
Yes for automatic checks; **Check now** still performs one request when you click it.
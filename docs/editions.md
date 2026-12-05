# China edition vs international edition

Every release ships two builds per platform: the **China edition** (`cn`, asset name without suffix) and the
**international edition** (`intl`, asset name contains `intl`). Both are the same application — same OCR
engines, same features, same file formats — and differ only in how models / runtimes are obtained, which
links the app shows, and the initial interface language.

[简体中文](editions.zh-CN.md)

## Which download should I pick?

- **In mainland China** → download the asset **without** `intl` in its name.
- **Anywhere else** → download the asset **with** `intl` in its name.

## What differs

| | China edition (no suffix) | International edition (`intl`) |
| --- | --- | --- |
| Intended network | Mainland China | Anywhere else |
| Models / runtimes | Import offline bundles downloaded from [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download); the app offers no in-app download | Download inside **Engine Center** from `huggingface.co` / `github.com`; offline bundles can be imported too |
| Initial UI language | Chinese (简体中文, `zh-CN`) | English (`en-US`) |
| GitHub download acceleration | Enabled by default (prefix `https://gh-proxy.org/`) | Disabled, connects directly |
| Official site / download page | [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) | [xkapp.dev](https://www.xkapp.dev/apps/glyphix/download) |

The interface language can be switched at any time in **Settings → Language**; the edition only decides
the initial value. Everything else in the UI behaves identically.

## Asset names

`<version>` is the release version, e.g. `0.1.1`.

| Platform | China edition | International edition | How to run |
| --- | --- | --- | --- |
| Windows 10/11 x64 (portable) | `Glyphix_<version>_win-x64_portable.zip` | `Glyphix_<version>_win-x64_portable_intl.zip` | Unzip, run `Glyphix\Glyphix.exe` |
| Linux x64 (tarball) | `Glyphix_<version>_linux-x64.tar.gz` | `Glyphix_<version>_linux-x64_intl.tar.gz` | `tar -xzf`, then `./Glyphix/Glyphix` |
| Debian / Ubuntu 24.04+ | `glyphix_<version>_amd64.deb` | `glyphix_<version>-intl_amd64.deb` | `sudo apt install ./<file>.deb`, then `glyphix` |
| Fedora 44+ / RHEL | `glyphix-<version>-1.x86_64.rpm` | `glyphix-<version>-1-intl.x86_64.rpm` | `sudo dnf install ./<file>.rpm`, then `glyphix` |
| macOS 14+ | No prebuilt package yet — build from source | same | — |

All builds are self-contained x64 bundles: no .NET runtime installation is required. `update.json` in the
release assets is the in-app update manifest, not a package.

## First use

1. Start the app and open **Engine Center**.
2. Get a model:
   - China edition: download a model bundle from [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download),
     then import it.
   - International edition: download the model directly inside Engine Center.
3. If your build also asks for a shared runtime, install or import it the same way.

## Troubleshooting

- International edition: in-app downloads stall or fail → set a proxy in **Settings → Proxy**.
- China edition: no download button in Engine Center is expected; use the import entry with a bundle
  downloaded from [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download).
- Switching editions means replacing the app with the other download; the two packages install into the
  same per-user locations, so settings and tasks are kept.

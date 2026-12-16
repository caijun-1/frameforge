# Release signing and verification

At the time of the v1.7.5 release, FrameForge public release binaries are **not
Authenticode code-signed**. `Get-AuthenticodeSignature` reports `NotSigned` and
Windows SmartScreen may warn on first launch. This page documents how release
binaries are built, published and verified, and what a signature check means today.

## Current status

- The public `FrameForge.exe` asset for v1.7.5 is built locally from the tagged
  source tree with `build.ps1` and self-tested with `--selftest`.
- It is **not signed** with an Authenticode certificate. No signing certificate,
  private key or SignPath credential is stored in this repository.
- [`.github/workflows/release.yml`](.github/workflows/release.yml) contains an
  optional `sign` job that can produce a signed **QA artifact** through SignPath
  when the repository variables are configured and the workflow is dispatched
  manually. It does not replace or upload public release assets.
- Public releases are created from the frozen, self-tested executable through
  `tools/github-api-release.ps1`, which verifies the SHA-256 and byte size before
  publishing.

## How a release is built and published

1. The maintainer builds from a tagged commit with `build.ps1 -VersionedOutput` on
   Windows using the in-box .NET Framework compiler.
2. `FrameForge.exe --selftest` must finish with `RESULT: OK` (or
   `RESULT: OK (N skipped)`). The frozen executable, its `.sha256` sidecar and
   acceptance evidence are kept under `deliverables/vX.Y.Z/`.
3. The sidecar hash and byte size are recorded in `docs/index.html`, the Chocolatey /
   Scoop / WinGet manifests and the release assets through
   `tools/stage-release-metadata.ps1`.
4. After the release commit is pushed, `tools/github-api-release.ps1` creates a
   draft, uploads `FrameForge.exe` and `FrameForge.exe.sha256`, checks their GitHub
   SHA-256 digests and sizes, and publishes only after the draft is verified.
5. The `verify` job in [`.github/workflows/release.yml`](.github/workflows/release.yml)
   checks out the tag and re-verifies the tag commit, the downloaded asset hash, the
   website hash and the package manifests.

## Verify a download

```powershell
Get-FileHash .\FrameForge.exe -Algorithm SHA256
Get-AuthenticodeSignature .\FrameForge.exe | Format-List Status, StatusMessage, SignerCertificate
```

- Compare the SHA-256 with the release asset, the `FrameForge.exe.sha256` sidecar,
  the hash shown on the [website](https://caijun-1.github.io/frameforge/) and the
  package manifests. The SHA-256 identifies the exact uploaded file.
- `Get-AuthenticodeSignature` is expected to report `Status : NotSigned` for current
  releases, so Windows may show a SmartScreen prompt. A `NotSigned` result is not a
  sign that the download is corrupt; check the SHA-256 instead.
- If an asset fails its SHA-256 check, or you cannot verify it, do not run it — open
  an issue.

## Rebuild it yourself

```powershell
git clone https://github.com/caijun-1/frameforge
cd frameforge
git checkout v1.7.5
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\FrameForge.exe --selftest
```

The build needs only the .NET Framework compiler that ships with Windows — no
Visual Studio, no .NET SDK, no package restore, no network access and no binary blobs
in the repository. The PE timestamp of a local rebuild differs from the official
build, so the SHA-256 will differ as well; the SHA-256 is for matching the official
release asset, while the source tree, `--selftest` and the `verify` workflow are how
you reproduce and audit it.

## What the software does and does not do

FrameForge is a performance tool for the user's own machine.

It does:

- read public performance counters, CPU/GPU sensors and (via Intel PresentMon) the
  frame-presentation events of the foreground game;
- change system settings the user already controls — process priority, power plan,
  timer resolution, Game DVR / fullscreen optimization, core affinity, interrupt
  affinity — each with a documented rollback path;
- apply a desktop-wide colour matrix through the Windows Magnification API.

It does not:

- inject into games, hook other processes or read game memory;
- install a kernel driver or a service;
- modify, patch or bypass any game file, anti-cheat or DRM component;
- bundle third-party binaries — PresentMon is downloaded from Intel and is not
  redistributed here;
- collect telemetry or upload data. Network access is limited to: the PresentMon
  download (automatic when FPS capture first needs it, or on request), GitHub release
  checks (manual, or automatic at startup only when you enable startup checks),
  update downloads you choose to install, and the optional RTSS download. Copying
  diagnostics only puts the summary on your clipboard until you share it.

## Contact

Release verification questions: 846287098@qq.com

---

## 中文摘要

- **签名现状**：当前公开发布件（含 v1.7.5）未做 Authenticode 代码签名，`Get-AuthenticodeSignature` 显示 `NotSigned`，Windows SmartScreen 可能提示；仓库内没有任何签名证书、私钥或签名服务凭据。
- **签什么**：只有可选的手动 SignPath `sign` job 会生成 QA 用签名产物，它不替换也不上传公开发布附件；公开 Release 一律使用本地冻结并自检通过的 `FrameForge.exe`。
- **怎么发布**：按固定流程从 tag 源码 `build.ps1` 构建、`--selftest` 自检、冻结产物；`tools/stage-release-metadata.ps1` 回填网站与包管理器哈希；`tools/github-api-release.ps1` 校验 SHA-256 与字节数后先草稿、再发布；`release.yml` 的 `verify` job 复查 tag、附件、官网与包管理器。
- **怎么验**：用 `Get-FileHash` 对照 Release、`.sha256`、官网与包管理器清单；当前 `Get-AuthenticodeSignature` 应为 `NotSigned`，SmartScreen 提示不代表哈希不对。
- **怎么复现**：`build.ps1` 只用系统自带的 .NET Framework 编译器，无第三方依赖、无联网、仓库内无二进制；重新构建的 PE 时间戳不同，SHA-256 也会不同。
- **不做什么**：不注入游戏、不读游戏内存、不装驱动、不改游戏文件、不收集遥测；联网仅限 PresentMon 下载、更新检查/下载与可选 RTSS 下载。

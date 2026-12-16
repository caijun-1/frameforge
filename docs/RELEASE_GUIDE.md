# FrameForge 版本更新手册

每次发版都按本手册执行。目标：版本号只有一个事实来源，网站、README、安装包清单、Release 资产与校验值全部同步，不出现“界面 1.7.1、属性 1.7.0、网站 1.6.5”。

## 1. 版本号规则

- 唯一事实来源：`src/Version.cs` 的 `AssemblyInformationalVersion`。
- 程序集版本固定四段：三段版本补 `.0`，例如 `1.7.2` → `1.7.2.0`。
- 以下三个属性必须完全一致，`build.ps1` 会强制校验：
  - `AssemblyVersion`
  - `AssemblyFileVersion`
  - `AssemblyInformationalVersion`
- `UpdateCheck.CurrentVersion` 直接读取程序集版本，不需要单独改。
- Git tag 与 Release 用 `v1.7.2` 形式。更新器比较完整版本；只有缺省的第四段与 `.0` 等价，非零修订号不能省略。

## 2. 每次发版必须改的地方

把下表中的 `X.Y.Z` 替换成新版本号。建议先全局搜索上一版版本号，逐条确认（例如发版 v1.7.5 时搜索 `1\.7\.4`，发版 v1.7.4 时搜索 `1\.7\.3`，按实际上一版替换）：

```powershell
Get-ChildItem -Recurse -File -Include *.cs,*.md,*.html,*.json,*.yaml,*.yml,*.nuspec,*.ps1,*.txt,*.manifest |
  Select-String -Pattern '1\.7\.4' | Select-Object Path,LineNumber,Line
```

### 2.1 程序与构建

| 文件 | 位置 | 修改 |
| --- | --- | --- |
| `src/Version.cs` | 第 8–10 行 | `AssemblyVersion`、`AssemblyFileVersion` 改为 `X.Y.Z.0`，`AssemblyInformationalVersion` 改为 `X.Y.Z` |
| `app.manifest` | `<assemblyIdentity version>` | 改为 `X.Y.Z.0` |
| `src/I18n.cs` | 中英两份 `{"set.version", "FrameForge X.Y.Z"}` | 两处都改，缺一处构建直接失败 |

### 2.2 README

| 文件 | 位置 | 修改 |
| --- | --- | --- |
| `README.md` | 版本徽章、下载链接文字、社交预览图 alt | `version-X.Y.Z` / `下载最新版 (vX.Y.Z)` / `FrameForge vX.Y.Z` |
| `README.md` | `## 更新日志` 顶部 | 插入 `### vX.Y.Z` 与中文更新内容 |
| `README.en.md` | 版本徽章、`Download Latest (vX.Y.Z)`、社交预览图 alt | 同上 |
| `README.en.md` | `## Recent Changelog` 顶部 | 插入 `### vX.Y.Z` 与英文更新内容 |

### 2.3 官网 `docs/index.html`

| 位置 | 内容 |
| --- | --- |
| 顶部品牌副标题 | `WINDOWS · X.Y.Z` |
| 顶部/移动菜单/首屏 CTA | `下载 vX.Y.Z`、`下载 FrameForge vX.Y.Z`（同时改 HTML 文案和底部 i18n 的 `nav_dl`、`cta_dl`） |
| 首屏 kicker | `WINDOWS NATIVE · VX.Y.Z · MIT` |
| HUD 区块描述 | 新版本特性（有变化才改） |
| 截图目录 | 新增或更新的截图放 `docs/screenshots/vX.Y.Z/`；若本次未重拍，确保 `docs/index.html` 引用的图片实际存在（可复用最近完整版本目录，当前为 `docs/screenshots/v1.5.0/`） |
| 源码校验区 | `核对 vX.Y.Z 发布件哈希`、`# vX.Y.Z FrameForge.exe SHA-256`、`#shaText` 填入新哈希 |
| 页脚 | `FrameForge vX.Y.Z · MIT License` |
| i18n 英文 | `nav_dl`、`cta_dl`、`ver_p`，以及 `hud_p`（如改） |

注意：`docs/index.html` 的当前版本槽位（品牌副标题、kicker、下载按钮、校验区、页脚及对应 i18n）由 3.5 的 `tools/stage-release-metadata.ps1` 按锚点改写；历史功能文案（如“v1.7.1 起”/“From v1.7.1”）和截图路径不是版本槽位，绝对不要改。改完用第 2 节的全局搜索确认没有残留旧版本号，并运行 `tools/verify-site-assets.ps1` 确认所有本地图片/视频引用都存在。

### 2.4 更新说明（中英文，每次必写）

每次发版都必须写更新说明，不能只改版本号。以下位置要在同一个提交里同步：

| 位置 | 语言 | 写什么 |
| --- | --- | --- |
| `docs/release-notes/vX.Y.Z.md` | 中文 | 完整更新说明，作为 Release 正文的中文部分 |
| `docs/release-notes/vX.Y.Z.en.md` | 英文 | 与中文逐条对应的完整英文说明 |
| `README.md` 的 `### vX.Y.Z` | 中文 | 精简版：一句话摘要 + 3–6 条要点 |
| `README.en.md` 的 `### vX.Y.Z` | 英文 | 与中文精简版信息一致 |
| `docs/index.html` 的 `hud_p` 等文案 | 中英 i18n | 功能或卖点有变化时更新；纯修复可以不改 |

发布脚本会把 `.md` 和 `.en.md` 按顺序拼接，中间加 `---`。不要在一个文件里同时写中英文，否则 Release 正文会重复。

#### 2.4.1 内容结构

中英文两份都按同样顺序写：

1. 标题：`# FrameForge X.Y.Z`
2. 一句话摘要：`> ...`，说清本次最重要的 1–3 件事
3. 分组正文：建议按“新增 / 优化 / 修复 / 兼容性”分组，每组 2–5 条
4. 升级说明：覆盖 exe 是否兼容旧配置、默认值或行为有无变化、用户是否需要手动操作

#### 2.4.2 写作要求

- 只写用户能感知的变化，不写内部类名、文件路径、commit hash、纯重构细节。
- 每条要点说清“改了什么 + 用户得到什么”，避免只写“优化了逻辑”。
- 行为变化、默认值变化、配置项改名必须写明，并说明旧配置是否自动迁移。
- 修复类要写触发场景，例如“更新器在 DNS 失败时不再一直转圈”。
- 没有内容的组直接删掉，不要保留空标题。
- 中英文必须同批提交，事实、数字、版本号一致；英文不要机翻腔，保留 Overlay、RTSS、PresentMon 等专有名词。
- 只有修复的补丁版本也要写说明，至少列出修复项，不能留空。

#### 2.4.3 术语对照

| 中文 | English |
| --- | --- |
| 叠加层 | overlay |
| 一键加速 | one-click boost |
| 实时加速 | real-time boost |
| 事务级回滚 | atomic rollback |
| 预设 | preset |
| 等宽数字 | tabular figures |
| 更新器 | updater |

#### 2.4.4 模板

`docs/release-notes/vX.Y.Z.md`：

```markdown
# FrameForge X.Y.Z

> 一句话说明本次版本最重要的变化。

## 新增

- ...

## 优化

- ...

## 修复

- ...

## 升级说明

- 覆盖 FrameForge.exe 即可升级，旧配置、单游戏策略与战绩历史自动兼容。
```

`docs/release-notes/vX.Y.Z.en.md` 使用同样的标题层级和分组，内容与中文逐条对应：

```markdown
# FrameForge X.Y.Z

> One-sentence summary of the most important changes.

## Added

- ...

## Improved

- ...

## Fixed

- ...

## Upgrade notes

- Replace FrameForge.exe to upgrade. Existing settings, per-game profiles and session history remain compatible.
```

README 的精简版只保留一句话摘要和最重要的 3–6 条，不复制整篇 Release 说明。

### 2.5 社交预览图与个人主页

这两处最容易漏，因为版本号烧进了图片或写在另一个仓库：

- `docs/social-preview.png`、`docs/social-preview.zh-CN.png`：横幅底部有 `vX.Y.Z` 字样，必须重绘图片，不能只改 README 文字。
- GitHub 个人主页仓库 `caijun-1/caijun-1` 的 `README.md`：
  - Featured 区块的 `Download Latest (vX.Y.Z)`
  - 图片 `alt="FrameForge vX.Y.Z"`
- 仓库设置里的 Social preview 图片：`Settings → Social preview → Edit → Upload`，上传新的 `docs/social-preview.png`。

### 2.6 包管理器清单

`packaging/` 只是本仓库的暂存清单，真正提交到 Chocolatey / Scoop / winget 官方源是另一套流程。

| 文件 | 修改 |
| --- | --- |
| `packaging/chocolatey/frameforge.nuspec` | `<version>`、`<releaseNotes>` |
| `packaging/chocolatey/tools/chocolateyInstall.ps1` | 下载 URL 的 tag、`checksum`（大写 SHA-256） |
| `packaging/chocolatey/tools/VERIFICATION.txt` | Version、两个 URL、文件大小、SHA256（大写） |
| `packaging/scoop/frameforge.json` | `version`、下载 URL、`hash`（小写 SHA-256） |
| `packaging/winget/manifests/j/JunCai/FrameForge/X.Y.Z/` | 由 `stage-release-metadata.ps1` 生成三份新版本清单。检查 1.28.0 的 `$schema`、`ManifestVersion` 和指向 README「数据与隐私」的 `PrivacyUrl`。保留历史目录 |

### 2.7 其他

- `.github/ISSUE_TEMPLATE/bug_report.yml`：版本占位符 `placeholder: "vX.Y.Z"`。
- 如果项目里有 `docs/PROMOTION_KIT.md` 等宣传文案提到版本，也一并检查（当前宣传包里的版本号与截图路径也要随发版更新）。

## 3. 标准发布流程

### 3.1 关闭正在运行的旧版本

Windows 会锁定 exe，占用时构建报 `CS0016`。先确认没有进程：

```powershell
Get-Process FrameForge -ErrorAction SilentlyContinue
```

有就请用户退出。普通终端无法结束管理员权限的 FrameForge 进程。

### 3.2 改版本号与文档

按第 2 节完成所有修改，尤其是 `src/Version.cs`、`app.manifest`、`src/I18n.cs` 三处，先改这三处再动其他文件。

### 3.3 构建

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -VersionedOutput
```

构建脚本会先校验版本三属性、manifest 与 I18n，再编译 `src` 下全部 `.cs`。输出应为 `version: X.Y.Z`，没有 `CS0016`。

`-VersionedOutput` 默认拒绝覆盖 `deliverables\vX.Y.Z\` 下已存在的冻结产物（exe 或 `.sha256`）；确需重打同一版本时显式加 `-Force`。构建完成后，无论是否 `-VersionedOutput`，脚本都会在 exe 旁写出小写 SHA-256 sidecar（`FrameForge.exe.sha256`，格式为“小写哈希 + 两个空格 + FrameForge.exe”），因此根目录 `FrameForge.exe.sha256` 不会停留在旧值。

### 3.4 自检

```powershell
$exe = (Resolve-Path .\deliverables\vX.Y.Z\FrameForge.exe).Path
$p = Start-Process -FilePath $exe -ArgumentList '--selftest' -WindowStyle Hidden -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "selftest failed" }
Get-Content (Join-Path $env:TEMP 'frameforge_selftest.log') -Tail 6
```

两条 CI 流程都要求退出码为 0，且日志最后一个非空行是 `RESULT: OK` 或 `RESULT: OK (N skipped)`。自检会向 Windows 查询一个随机命名的空任务，并用 `TASK_VALIDATE_ONLY` 验证登录任务 XML。没有权限、服务未启动或硬件不可用时，请在报告里注明跳过的项目。

再确认文件属性：

```powershell
(Get-Item -LiteralPath $exe).VersionInfo | Select-Object FileVersion,ProductVersion
```

应得到 `X.Y.Z.0` 与 `X.Y.Z`。

### 3.5 回填 SHA-256（唯一回填步骤）

构建完成后不要再重新编译，否则 PE 时间戳会改变哈希。`build.ps1 -VersionedOutput` 已写出 `deliverables\vX.Y.Z\FrameForge.exe.sha256`，先核对 sidecar 与 exe 实际哈希完全一致（小写哈希 + 两个空格 + `FrameForge.exe`）：

```powershell
$exe = (Resolve-Path .\deliverables\vX.Y.Z\FrameForge.exe).Path
$sha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$sidecar = (Get-Content -LiteralPath "$exe.sha256" -Raw -Encoding ASCII).Trim()
if ($sidecar -ne "$sha  FrameForge.exe") { throw "sidecar mismatch: $sidecar" }
$sha
```

然后用 `stage-release-metadata.ps1` 一次性回填网站与包管理器（不要手工重复填哈希）：

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\stage-release-metadata.ps1 -Exe $exe -ExpectedSha256 $sha -Write
```

脚本会校验 exe 与 sidecar、版本三元组与 `ProductVersion`、中英文更新说明与 README 顶部条目，然后更新：`docs/index.html`（只改写当前版本锚点与 `#shaText`，历史文案和截图路径不动）、Chocolatey `checksum` / `VERIFICATION.txt`（SHA 与文件大小）、Scoop `hash`、winget 新版本目录与 `InstallerSha256`。脚本可重复执行且结果一致；最后运行网站本地引用检查：

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\verify-site-assets.ps1
```

它会解析 `docs/index.html` 的 `src`/`href`/`poster`/`data-src`，跳过外链、`mailto:`、`data:`、`javascript:`、`//`、纯 `#` 锚点与空值，对本地相对路径（含 `screenshots/`、`assets/`）检查文件是否存在，缺图直接失败。

### 3.6 提交并推送

只提交与本次发版相关的文件，不要带上根目录旧截图、临时视频、内部评审文档或 `deliverables/`。推荐先暂存全部未忽略改动，再逐项核对清单，避免漏掉源码、脚本、构建配置或测试：

```powershell
git add -A
git status --short
git diff --cached --stat
git commit -m "release: FrameForge vX.Y.Z (<一句话摘要>)"
```

提交前确认 `git status --short` 里的条目都属于本次发版（源码、构建脚本、测试、文档、发布说明、网站、包管理器清单、`.github`、`tools/`）；`deliverables/`、旧截图、临时视频与内部草稿不应出现。本次未新增或重拍截图时无需 `docs/screenshots/vX.Y.Z` 目录，但 `docs/index.html` 引用的图片必须已存在。

推送走 REST API（避免本地分支或历史与远端不一致时误用强推，且由脚本校验 tree 完全一致）：

```powershell
$push = & .\tools\github-api-push.ps1
$push
```

脚本要求本地只比远端多一个提交，且远端 HEAD 的 tree 等于本地父提交的 tree（若远端 tree 已等于本地 tree 则返回 `AlreadyPushed=True` 与远端 Commit，不重复推送）。满足时脚本逐 blob 上传并在服务端重建、校验 tree 后创建提交；历史或 tree 不一致会直接失败，不会重写历史。

不要使用 `--force` 推 main。

#### 3.6.1 推送后同步本地引用

`tools/github-api-push.ps1` 只通过 REST 更新远端，不会移动本地 `HEAD`、分支或 tag；推送后本地 `main` 仍可能停在原提交、本地 tag 也可能停在旧版本（当前仓库就出现过 HEAD `c05836d` 与远端 `e18c68c` tree 相同、本地 tag 只到 v1.5.0 的情况）。推送成功后执行：

```powershell
git fetch origin --tags
git rev-parse 'HEAD^{tree}'
git rev-parse 'origin/main^{tree}'
```

两行 tree 必须一致（提交 SHA 可以不同，以 REST 返回并用于 Release 的远端 Commit 为准）。确认后把本地 main 对齐到远端提交，并补齐本地 tag（`main` 通常处于检出状态，`git branch -f main` 会报“无法强制更新已检出分支”，所以用 `git reset --hard`；它会丢弃未提交改动，先确认 `git status --short` 为空）：

```powershell
git status --short
git reset --hard origin/main
git tag vX.Y.Z origin/main
```

如果 `git fetch origin --tags` 已经拉到了远端同名 tag，本地 tag 会直接指向远端 tag 的真实提交，此时不要再 `git tag -f` 改指；只有本地缺少该 tag 时才用上面的 `git tag vX.Y.Z origin/main` 创建。若本次 tag 由 §3.7 的 Release API 在发布时创建，则推送后 `git fetch` 可能还看不到 `vX.Y.Z`，先在本地用 `git tag vX.Y.Z origin/main` 记录即可（发布后再 `git fetch origin --tags` 核对 tag 指向的远端提交）。这一步只对齐本地引用，不要 `git push --force` 改写远端。若 `git fetch` 不可用，先用 REST 返回的 Commit 核对 tree，再执行 `git reset --hard <remote-commit>` 与 `git tag vX.Y.Z <remote-commit>`（本地已有同名 tag 时跳过）。

### 3.7 创建草稿、校验附件并正式发布

GitHub Actions 在 tag 推送时仍可构建和自检，但不会发布或替换附件。正式发布只用已通过验收的同一个 EXE。网站与包管理器的 SHA 已在 3.5 回填，并随 3.6 的提交推送，这里只创建草稿、校验附件并发布，不再二次提交。

REST 推送会返回实际远端提交的 Commit 字段（提交 SHA 可能与本地不同，tree 必须一致）。用该 SHA 写入 Release；不要隐式引用随后可能移动的 main。`github-api-release.ps1` 会先核对 `-Tag` 与 exe 的 `ProductVersion`、exe 与 sidecar 的 SHA-256，全部一致后才读取凭据；凭据只从现有 Git Credential Manager 会话读到进程内存，不写到临时文件或输出。

~~~powershell
$tag = 'vX.Y.Z'
$exe = (Resolve-Path .\deliverables\vX.Y.Z\FrameForge.exe).Path
$sha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$remote = $push.Commit
$notes = @("docs\release-notes\$tag.md", "docs\release-notes\$tag.en.md")
$assets = @($exe, "$exe.sha256")
$draft = & .\tools\github-api-release.ps1 -Tag $tag -Target $remote -ExpectedSha256 $sha -Notes $notes -Assets $assets -Draft
$draft
~~~

脚本确认两个附件的 GitHub SHA-256、字节数、标签、目标 commit 和中英文说明一致，才返回成功的草稿 ID。草稿上传中断时，用相同参数加 -UpdateId <ID> 续传，已有附件会再检查，不会覆盖。对验收通过的草稿执行单独一步：

~~~powershell
& .\tools\github-api-release.ps1 -Tag $tag -Target $remote -ExpectedSha256 $sha -Notes $notes -Assets $assets -UpdateId $draft.ID -PublishVerified
~~~

如果使用网页手动提交，也要先创建草稿、核对目标提交和已上传附件字节，再发布。勿因发布路径变化重新编译或覆盖附件。

`release.yml` 的 `verify` job 会 checkout 该 tag，先运行 `tools/verify-site-assets.ps1` 检查本地图片/视频引用，再核对 tag 指向、Release 附件字节、官网 SHA 与包管理器哈希。因此 tag 必须包含本次修改后的 `docs/index.html` 与 `tools/verify-site-assets.ps1`；若沿用不含检查脚本的旧 tag，先把 tag 移到发布提交并重新触发验证。

### 3.8 发布后验证

```powershell
# Release 是否存在、正文和资产是否齐全
$r = Invoke-RestMethod "https://api.github.com/repos/caijun-1/frameforge/releases/tags/vX.Y.Z"
$r.tag_name; $r.body.Substring(0, 40); $r.assets | Select-Object name,size

# 标签指向的提交
(Invoke-RestMethod "https://api.github.com/repos/caijun-1/frameforge/git/ref/tags/vX.Y.Z").object.sha

# 官网是否已更新（Pages 可能有延迟）
$html = (Invoke-WebRequest "https://caijun-1.github.io/frameforge/?t=$(Get-Date -Format o)" -UseBasicParsing).Content
$html -match 'X\.Y\.Z'
$html -match '<旧版本号>'
```

最后人工打开 Release 页面与官网确认：

- 中文正文正常，不是乱码，也没有中英重复。
- `FrameForge.exe` 与 `FrameForge.exe.sha256` 都在，大小非 0。
- 官网下载按钮、页脚版本、SHA-256 都是新值。
- 个人主页 Featured 区块与横幅图片都是新版本。

### 3.9 交付物与验收证据留档

`deliverables/` 已被 `.gitignore` 忽略，只留在本机用于验收与发布，不要提交。每个版本目录除 `FrameForge.exe` 与 `FrameForge.exe.sha256` 外，应同时保留验收证据，便于回溯“发布的就是验收过的那个文件”：

- `deliverables/vX.Y.Z/验收说明.txt`（或 `更新说明.md`、`Release-notes.en.md`）：验收结论、测试环境、已知限制。
- `deliverables/vX.Y.Z/checks/build-inputs.sha256`：构建输入（`src/`、`app.manifest`、`app.ico`、`assets/ref/` 等）的哈希清单。
- `deliverables/vX.Y.Z/checks/selftest-*.log`：至少一次完整 `--selftest` 日志（保留 `RESULT: OK` 或 `RESULT: OK (N skipped)` 行）。

生成清单后，在 Windows 上运行 `winget validate --manifest .\packaging\winget\manifests\j\JunCai\FrameForge\X.Y.Z`。本地清单验证通过后还需要核对公开链接与附件哈希。官方审核状态以对应 PR 为准，遇到远端扫描并发冲突时不要修改本机 Defender 设置。

## 4. 常见问题

| 现象 | 原因 | 处理 |
| --- | --- | --- |
| `CS0016: 未能写入输出文件` | 旧 exe 正在运行 | 退出 FrameForge；管理员进程需用户手动退出 |
| 界面版本对、属性旧 | 三个 Assembly 属性不一致 | 以 `src/Version.cs` 为准同步，`build.ps1` 会拦截 |
| `src/I18n.cs set.version mismatch` | 中英两处漏改一处 | 两处都改成 `FrameForge X.Y.Z` |
| Release 正文为空或资产缺失 | `-File` 把逗号参数当成一个字符串 | 用 `-Command` + 逗号数组；已创建则用 `-UpdateId` 修补 |
| `No existing GitHub credential for this owner; sign in through Git Credential Manager first.` | 本机 Git Credential Manager 没有该 owner 的现有凭据（脚本设置 `GIT_TERMINAL_PROMPT=0`、`GCM_INTERACTIVE=Never`，不会弹登录窗） | 先在交互终端登录一次 Git Credential Manager（或 `gh auth login`）保存凭据，再重跑脚本。`tools/github-auth.ps1` 通过内存管道把 `protocol=https`、`host=github.com`、`username=<owner>` 喂给 `git credential fill`（`$protocol | & git credential fill 2>$null`），不写临时文件、也不做文件式 stdin 重定向 |
| Release 正文缺中文或英文 | 只建了一份说明，或把双语塞进一个文件 | 按 2.4 建 `.md` 与 `.en.md` 两份，内容逐条对应 |
| 更新说明只有“优化若干问题” | 没有写用户可感知的变化 | 按 2.4.2 补具体场景与结果 |
| 官网还是旧版本 | Pages 构建延迟或没推送 docs | 检查远端 main 的 `docs/index.html`，等 1–2 分钟强刷 |
| 个人主页版本没变 | 改的是本仓库 README，不是 `caijun-1/caijun-1` | 单独更新个人主页仓库的 README |
| 横幅图片仍是旧版本 | 版本号烧在 PNG 里 | 重绘 `docs/social-preview*.png` 并重新上传 Social preview |
| winget 旧版本被改坏 | 直接改旧版本目录 | 每次新建 `X.Y.Z` 目录，旧目录保持原样 |

## 5. 发布前检查清单

- [ ] `src/Version.cs` 三个属性一致
- [ ] `app.manifest` 版本一致
- [ ] `src/I18n.cs` 中英 `set.version` 都与新版本一致
- [ ] README / README.en 徽章、下载文字、更新日志已改
- [ ] `docs/index.html` 所有可见版本号、i18n 文案、SHA-256 已改
- [ ] 新版本中英文发布说明已创建
- [ ] 中英文发布说明逐条对应，没有空章节，修复项也写明触发场景
- [ ] README 中英文更新日志已添加，摘要与发布说明一致
- [ ] 网站功能文案（如 `hud_p`）在功能变化时已同步中英文
- [ ] 社交预览图已重绘，个人主页与仓库 Social preview 已更新
- [ ] Chocolatey / Scoop / winget 清单已更新，SHA 大小写正确
- [ ] `bug_report.yml` 版本占位符已改
- [ ] `build.ps1 -VersionedOutput` 构建成功，且未加 `-Force` 覆盖已冻结产物
- [ ] `--selftest` 退出码 0，输出 `RESULT: OK` 或 `RESULT: OK (N skipped)`
- [ ] exe 属性为 `X.Y.Z.0` / `X.Y.Z`
- [ ] `.sha256` 文件格式为“小写哈希 + 两个空格 + FrameForge.exe”
- [ ] `stage-release-metadata.ps1 -Write` 已执行（网站与包管理器只在此处回填 SHA）
- [ ] `tools/verify-site-assets.ps1` 通过（本地图片/视频引用无缺失）
- [ ] 只提交了发版相关文件（含 `docs/screenshots/vX.Y.Z`，如本次有截图变更）
- [ ] REST 推送成功，远端 main 已更新
- [ ] 本地 main 与 tag 已按 3.6.1 对齐 origin
- [ ] `release.yml` 的 `verify` job 通过（site assets、tag、附件字节与包管理器哈希）
- [ ] Release 正文、两个资产、tag 指向正确
- [ ] Release 正文中文正常、无乱码、无中英文重复
- [ ] 官网与个人主页显示新版本
- [ ] `deliverables/vX.Y.Z/` 已保留验收说明、`checks/build-inputs.sha256` 与 selftest 日志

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

把下表中的 `X.Y.Z` 替换成新版本号。建议先全局搜索旧版本号，逐条确认：

```powershell
Get-ChildItem -Recurse -File -Include *.cs,*.md,*.html,*.json,*.yaml,*.yml,*.nuspec,*.ps1,*.txt,*.manifest |
  Select-String -Pattern '1\.7\.1' | Select-Object Path,LineNumber,Line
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
| 源码校验区 | `核对 vX.Y.Z 发布件哈希`、`# vX.Y.Z FrameForge.exe SHA-256`、`#shaText` 填入新哈希 |
| 页脚 | `FrameForge vX.Y.Z · MIT License` |
| i18n 英文 | `nav_dl`、`cta_dl`、`ver_p`，以及 `hud_p`（如改） |

注意：`docs/index.html` 里 `1.7.x` 出现的位置较多，改完用第 2 节的全局搜索确认没有残留旧版本号。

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
| `packaging/winget/manifests/j/JunCai/FrameForge/X.Y.Z/` | 新建版本目录，复制上一版的三个 yaml，改 `PackageVersion`、`InstallerUrl`、`InstallerSha256`、`ReleaseNotesUrl`；不要改旧版本目录 |

### 2.7 其他

- `.github/ISSUE_TEMPLATE/bug_report.yml`：版本占位符 `placeholder: "vX.Y.Z"`。
- 如果项目里有 `docs/PROMOTION_KIT.md` 等宣传文案提到版本，也一并检查。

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

### 3.4 自检

```powershell
$exe = (Resolve-Path .\deliverables\vX.Y.Z\FrameForge.exe).Path
Start-Process -FilePath $exe -ArgumentList '--selftest' -Wait
Get-Content (Join-Path $env:TEMP 'frameforge_selftest.log') -Tail 6
```

最后一行必须是 `RESULT: OK`。

再确认文件属性：

```powershell
(Get-Item -LiteralPath $exe).VersionInfo | Select-Object FileVersion,ProductVersion
```

应得到 `X.Y.Z.0` 与 `X.Y.Z`。

### 3.5 生成并回填 SHA-256

构建完成后不要再重新编译，否则 PE 时间戳会改变哈希。

```powershell
$h = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLower()
"$h  FrameForge.exe" | Set-Content -LiteralPath "$exe.sha256" -Encoding ASCII
$h
```

然后：

1. 把哈希填入 `docs/index.html` 的 `#shaText`（小写）。
2. 把大写哈希填入 Chocolatey 的 `checksum` 与 `VERIFICATION.txt`。
3. 把小写哈希填入 `packaging/scoop/frameforge.json` 的 `hash`。
4. 把大写哈希填入 winget installer yaml 的 `InstallerSha256`。
5. 更新 `VERIFICATION.txt` 里的文件大小（字节 / KB）。

### 3.6 提交并推送

只提交与本次发版相关的文件，不要带上截图、临时视频、内部评审文档：

```powershell
git add src/Version.cs app.manifest src/I18n.cs README.md README.en.md docs/index.html `
        docs/release-notes/vX.Y.Z.md docs/release-notes/vX.Y.Z.en.md `
        docs/social-preview.png docs/social-preview.zh-CN.png `
        packaging .github/ISSUE_TEMPLATE/bug_report.yml
git commit -m "release: FrameForge vX.Y.Z (<一句话摘要>)"
```

推送走 REST API（本机 git 协议不可达）：

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\github-api-push.ps1
```

脚本要求远端 HEAD 等于本地父提交。如果因为提交消息编码导致哈希漂移，会回退为“远端 tree 与本地父提交 tree 相同”才继续，不会重写历史。

不要使用 `--force` 推 main。

### 3.7 创建草稿、校验附件并正式发布

GitHub Actions 在 tag 推送时仍可构建和自检，但不会发布或替换附件。正式发布只用已通过验收的同一个 EXE。先用脚本准备本地网站与包管理器 SHA，再提交并推送源代码：

~~~powershell
$exe = (Resolve-Path .\deliverables\vX.Y.Z\FrameForge.exe).Path
$sha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
& .\tools\stage-release-metadata.ps1 -Exe $exe -ExpectedSha256 $sha -Write
~~~

REST 推送会返回实际远端提交的 Commit 字段（提交 SHA 可能与本地不同，tree 必须一致）。用该 SHA 写入 Release；不要隐式引用随后可能移动的 main。凭据只从现有 Git Credential Manager 会话读到进程内存，不写到临时文件或输出。

~~~powershell
$tag = 'vX.Y.Z'
$remote = '上一步验证过的远端 Commit SHA'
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

## 4. 常见问题

| 现象 | 原因 | 处理 |
| --- | --- | --- |
| `CS0016: 未能写入输出文件` | 旧 exe 正在运行 | 退出 FrameForge；管理员进程需用户手动退出 |
| 界面版本对、属性旧 | 三个 Assembly 属性不一致 | 以 `src/Version.cs` 为准同步，`build.ps1` 会拦截 |
| `src/I18n.cs set.version mismatch` | 中英两处漏改一处 | 两处都改成 `FrameForge X.Y.Z` |
| Release 正文为空或资产缺失 | `-File` 把逗号参数当成一个字符串 | 用 `-Command` + 逗号数组；已创建则用 `-UpdateId` 修补 |
| `no stored github credential` | 凭据读取方式不兼容 `-File` | 脚本已改为临时文件重定向 stdin；仍失败则先执行一次 `git credential fill` 登录 |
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
- [ ] `build.ps1` 构建成功
- [ ] `--selftest` 输出 `RESULT: OK`
- [ ] exe 属性为 `X.Y.Z.0` / `X.Y.Z`
- [ ] `.sha256` 文件格式为“小写哈希 + 两个空格 + FrameForge.exe”
- [ ] 只提交了发版相关文件
- [ ] REST 推送成功，远端 main 已更新
- [ ] Release 正文、两个资产、tag 指向正确
- [ ] Release 正文中文正常、无乱码、无中英文重复
- [ ] 官网与个人主页显示新版本

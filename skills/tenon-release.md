# TenonAdmin 发布新版本（tenon-release）

**仅用于 TenonAdmin（榫卯）本仓。** 前后端同仓、**同版本号一起发**。本 skill 是 agent 可执行的发布流程；操作细节与「为什么」见 [`docs/releasing.md`](../docs/releasing.md)（人类 runbook，环境侧真源）。

**节奏**：开发在 `dev`，发布在 `main`。先合 `dev` → `main`，再在 **`main` 上**打 `v*` tag。推 tag 触发 `backend-release`，全绿才推 nuget.org。推送标签会触发不可逆的发包流程，已发布的 NuGet 包只能取消列出。

**发行版同步**：每次发布都要完成 GitHub 与 Gitee 的发行版核验。Gitee 的代码、标签同步与发行版记录分别检查；目前 `backend-release` 只创建 GitHub Release，Gitee 发行版需要按[操作文档](../docs/releasing.md#四github-与-gitee-发行版同步)另行创建或更新。

**版本号由用户决定。** 准备发布不授权提交、推送、合并或对外发布。合并与推送标签分别核对权限。只有用户在当次发布中明确授权向指定仓库和远端推送指定版本的标签，助手才可按 §2.3 执行。发布前验收未通过时先处理缺口。

---

## 触发

用户说「TenonAdmin 发版 / tenon-release / 打 tag / 推 nuget / 准备 X.Y.Z / GitHub、Gitee 发行版同步或补发」或 `/tenon-release` 时用本 skill。不要在普通 feature 提交流程里自动进入，也不要在其他仓库误用。

仅补齐已发布版本的 Gitee 发行版时，直接执行第 3 节的 GitHub 说明核验和 Gitee 同步，使用现有 tag 及其 `CHANGELOG.md`。按操作文档核对原发布凭据；保留已发布版本号、标签和 NuGet 包，无需重走定版、构建、合并或推 tag。

---

## 0. 定版

1. 确认发版源分支：默认 `dev`；若用户指定其他分支，设为 `$source`，下文都使用该值。同步并切到它（PowerShell）：

   ```powershell
   $source = 'dev' # 替换为用户确认的发版源分支
   git fetch origin --tags
   if (git show-ref --verify --quiet "refs/heads/$source") {
     git switch $source
   } else {
     git switch --track -c $source "origin/$source"
   }
   git pull --ff-only origin $source
   ```
2. 读当前：
   - 最新发布 tag：`git tag -l 'v*' --sort=-v:refname | Select-Object -First 5`
   - 前端：`web/package.json`、`web-react/package.json` 的 `version`
   - **文档站导航徽章**：`site/.vitepress/config.ts` 里中/英两处 `{ text: '…', link: '…/CHANGELOG.md' }`（当前应是上一发布版）
   - CHANGELOG：`## Unreleased` 下有无实质条目
3. 与用户确认目标版本 `X.Y.Z`（semver）与发布日 `YYYY-MM-DD`。

**完成标准**：用户明确说出目标版本号；本地在 `$source` 且工作区干净，或用户知情接受脏树。

---

## 1. 准备（可逆，在 `$source`）

### 1.1 CHANGELOG

保留顶部空的 `## Unreleased`，把待发布条目移到紧随其后的 `## X.Y.Z - YYYY-MM-DD`。条目按 **真实 diff** 写，按 Keep a Changelog 归类（Added / Fixed / Changed / Removed）。别照提交标题猜。

拉自上个 tag 以来、排除巡检 ledger 的提交：

```powershell
git log "v<上一版>..$source" --oneline | Select-String -NotMatch 'chore\(review\): patrol ledger'
```

**完成标准**：`CHANGELOG.md` 已有 `## X.Y.Z - ` 标题；`## Unreleased` 空段保留在顶部（给下一版攒）；用户看过条目无异议。

### 1.2 bump 版本号（前端 + 文档站，四处齐）

后端不用改文件版本，tag 的 `-p:Version` 注入。**前端两套模板 + 文档站导航徽章必须一起改到 `X.Y.Z`**——漏文档站会在站顶导航显示旧版（0.3.0 发版时漏过一次）。

| 位置 | 改什么 |
|------|--------|
| `web/package.json` | `version` |
| `web-react/package.json` | `version` |
| `web/package-lock.json` | 顶层 `version` + `packages[""].version` |
| `web-react/package-lock.json` | 同上 |
| **`site/.vitepress/config.ts`** | **英文 nav + 中文（`zh`）nav 各一处**版本徽章 `{ text: 'X.Y.Z', link: 'https://github.com/Tenon-Net/TenonAdmin/blob/main/CHANGELOG.md' }`。搜 `text: 'P.Q.R'` 应正好两处，都改成新版 |

不要改文档正文里的历史版本号（如 getting-started 举例、pro-table 的 npm 包 pin）——那些不是发布徽章。

核对无残留（旧版 `P.Q.R`）：

```bash
# PowerShell
Select-String -Path web/package*.json,web-react/package*.json -Pattern '"version": "P.Q.R"'
Select-String -Path site/.vitepress/config.ts -Pattern "P\.Q\.R"
# 文档站徽章必须已是新版（期望 2 处）
Select-String -Path site/.vitepress/config.ts -Pattern "text: 'X.Y.Z'"
```

**完成标准**：两套前端 version、两处文档站徽章、CHANGELOG 标题三者一致；`config.ts` 无旧版 `text: 'P.Q.R'`。

### 1.3 本地验绿

CI 会再跑；本地先绿，避免白打 tag。本机内存紧时**串行**，不要并行 vue-tsc 与 `dotnet test`：

CI（`web-ci.yml`/`web-react-ci.yml`）在 test/build 前还跑 `lint`，本地也一起过一遍，别等推上去才红。`web-react` 的 vitest 是**串行配置**（`pool: forks`），CI 里为此把单测拆成 3 个 `--shard` 分开跑——直接跑不分片的 `npm test` 会把主进程堆撑爆 OOM（见 `web-react-ci.yml` 里的注释），本地验绿也要分片跑，不要图省事合成一条 `npm test`：

```powershell
Push-Location web
try {
  npm run lint
  if ($LASTEXITCODE -ne 0) { throw 'Vue lint failed' }
  npm test
  if ($LASTEXITCODE -ne 0) { throw 'Vue tests failed' }
  npm run build
  if ($LASTEXITCODE -ne 0) { throw 'Vue build failed' }
} finally { Pop-Location }

Push-Location web-react
try {
  npm run lint
  if ($LASTEXITCODE -ne 0) { throw 'React lint failed' }
  1..3 | ForEach-Object {
    npx vitest run --shard=$_/3
    if ($LASTEXITCODE -ne 0) { throw "React tests failed (shard $_/3)" }
  }
  npm run build
  if ($LASTEXITCODE -ne 0) { throw 'React build failed' }
} finally { Pop-Location }

dotnet test backend/TenonAdmin.slnx -c Release
if ($LASTEXITCODE -ne 0) { throw '.NET tests failed' }
```

**完成标准**：lint + 测试 + build（含 dotnet test）全部 exit 0。任一步红则停，修在 `$source`，不进入第二节。

### 1.4 提交发布准备改动（需明确授权）

```text
chore(release): prepare X.Y.Z — changelog + frontend/site version bumps
```

**完成标准**：该提交在 `$source` 上，且 diff 含 `site/.vitepress/config.ts`；`git status` 干净。

---

## 2. 发布（不可逆：合 main + 打 tag）

### 2.1 推送已授权的源分支与快进检查

```powershell
git fetch origin
git push origin $source
git merge-base --is-ancestor origin/main "origin/$source"
if ($LASTEXITCODE -eq 0) { Write-Host '可 ff' } else { Write-Host '有分叉，需真合并' }
```

有分叉时：真合并 `origin/$source`，确认 CHANGELOG / 版本号没被顶回旧值，再继续。

### 2.2 合 main（需用户确认）

向用户复述将执行：

1. `main` 快进（或合并）到含准备提交的 `$source`
2. `git push origin main`

用户同意后再跑。为保护本地提交，不重置或强推 `main`；本地 `main` 与远端不一致时停下，查明未推送提交的归属后再继续。PowerShell：

```powershell
git fetch origin
if (git show-ref --verify --quiet refs/heads/main) {
  git switch main
} else {
  git switch --track -c main origin/main
}
if ((git rev-parse main) -ne (git rev-parse origin/main)) {
  throw 'Local main differs from origin/main; inspect it before merging.'
}
git merge --ff-only "origin/$source" # 有分叉时，用户确认后改为 git merge "origin/$source"
git push origin main
```

**完成标准**：`origin/main` 的 tip 含 `chore(release): prepare X.Y.Z`。

### 2.3 创建并推送发布标签

合并后、推送前再次核对本次授权中的**仓库、版本、远端**和实际目标。确认用户已明确允许推送该标签并知悉会触发 NuGet 发布。授权已覆盖这些内容时无需重复询问。仅同意合并、以往授权或命令示例都不构成推送授权。缺失或目标变化时，完成本地核验后只确认未决部分。

以下示例使用 `origin` 和 `vX.Y.Z`。执行时使用本次指定的远端和版本，并检查所有实际推送地址均属于获准仓库。不要输出含凭证的地址。

核对 `HEAD`、`main` 和授权远端最新的 `main` 指向同一提交。已有同名标签时先检查本地和远端目标，避免覆盖、误推旧标签或重复触发。

```powershell
git fetch origin
if ($LASTEXITCODE -ne 0) { throw 'Failed to refresh origin.' }
$head = git rev-parse HEAD
$main = git rev-parse main
$originMain = git rev-parse origin/main
if (-not $head -or -not $main -or -not $originMain -or ($head -ne $main) -or ($head -ne $originMain)) {
  throw 'Tag target is not the current origin/main tip.'
}
git tag vX.Y.Z $head
if ($LASTEXITCODE -ne 0) { throw 'Tag creation failed. Inspect existing refs before retrying.' }
git push origin refs/tags/vX.Y.Z:refs/tags/vX.Y.Z
if ($LASTEXITCODE -ne 0) { throw 'Check the remote tag and release status before retrying.' }
```

在获准远端核实 `vX.Y.Z` 指向已核验的提交，并记录对应的 `backend-release` run ID。可用 `gh run watch <run-id> --exit-status` 跟踪。

> 若标签错误或推送结果不明，先查远端、工作流与包状态。删除、覆盖或重打标签必须另获明确授权。删除标签无法撤销已发布的包。

---

## 3. 发布后

1. **盯 CI**：获取这次 `backend-release` 的 run ID 后执行 `gh run watch <run-id> --exit-status`，或在 Actions 页面等它完成。`verify`（build + test + template smoke + openapi）全绿才 `pack-push`。验证失败时不发包，在 `$source` 修复。标签处理按 §2.3 的授权边界执行。
2. **GitHub Release 说明**：`gh release create --generate-notes` 只看已合并 PR，本仓常见「直推 dev」会漏功能。按[发布后操作](../docs/releasing.md#三发布后)提取已发布 tag 中 CHANGELOG 的对应段，确认读取成功且正文非空后更新 GitHub Release，核验后再同步 Gitee。
3. **Gitee 发行版**：按[操作文档](../docs/releasing.md#四github-与-gitee-发行版同步)核对 `tenon-net/TenonAdmin`。先等仓库同步并确认两边 tag 指向同一提交，再创建缺失发行版或更新已有记录；标题、正文和正式版/预发布状态与核验后的 GitHub Release 一致。更新后从 API 回读，并检查公开发行版页面。标签缺失或提交不一致时，先修复 Gitee 仓库同步；发行版同步失败时，只补齐该记录并报告缺口。
4. **文档站**：准备提交若改了 `site/**`（**必须含导航徽章**），合 `main` 会触发 `docs.yml`。获取这次 `docs.yml` 的 run ID 后执行 `gh run watch <run-id> --exit-status`，确认 lint/build/deploy 绿。若徽章是事后补提，也要单独确认这一 run 绿。
5. 切回 `$source` 继续开发；下一版从新的 `## Unreleased` 攒。

**完成标准**：nuget.org 可见 `TenonAdmin` 的 `X.Y.Z`；GitHub、Gitee 都有对应发行版，tag 指向同一提交，标题、正文和正式版/预发布状态一致，正文与该 tag 的 CHANGELOG 该节一致；两边公开发行版页面可见；两前端 version **与文档站导航徽章**均为 `X.Y.Z`；`docs.yml` 在带 site 改动时已绿。任一项未完成，应明确报告具体缺口，不能宣布全部发布完成。仅补齐 Gitee 时，完成标准为本次版本的两边发行版同步与核验通过。

---

## 发布核对

- 发布标签指向已核验的 `main` 最新提交。
- Vue、React、锁文件及 `site/.vitepress/config.ts` 的中英导航徽章与目标版本一致。
- NuGet 通过 CI 发布，不在本地运行 `dotnet nuget push` 绕过检查。
- 发布内容以标签和 `CHANGELOG.md` 为准，详见 `docs/releasing.md` 与 `CHANGELOG.md` 文首。

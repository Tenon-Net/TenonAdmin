# 发布流程(Release Runbook)

TenonAdmin 前后端同仓、**同版本号一起发**。后端以 NuGet 包发布(版本由 tag 的 `-p:Version` 注入);前端版本号是登录页页脚的构建期常量(`web/package.json` 与 `web-react/package.json`,两套模板各一份);文档站顶栏徽章在 `site/.vitepress/config.ts`(中/英各一处)——三处必须一起 bump,否则用户在 UI / 文档站看到的版本和实际跑的包对不上。

节奏:**开发在 `dev`,发布在 `main`**——先把 `dev` 合进 `main`,再在 **`main`** 上打 `v*` tag。tag 与分支无关,但 `backend-release` 有闸门:被打 tag 的提交若不在 `main` 上,发布直接拒。**推 tag = 触发发布到 nuget.org,不可逆**(nuget 只能 unlist,不能删)。

**每次发布都要同步 GitHub 与 Gitee 的发行版。** GitHub 是发布源，Gitee 在平台侧同步仓库代码和标签；发行版的标题、正文和正式版/预发布状态需要单独核对。目前 `backend-release` 只创建 GitHub Release，Gitee 发行版按[第四节](#四github-与-gitee-发行版同步)另行创建或更新。

## 一、准备(可逆,在 `dev` 上做)

1. **定版 CHANGELOG**:保留顶部空的 `## Unreleased`,把待发布条目移到紧随其后的 `## X.Y.Z - YYYY-MM-DD`,按 Keep a Changelog 归类(Added / Fixed / Changed / Removed)。条目按**真实 diff** 写,别照提交标题猜——快速拉自上个 tag 以来、排除巡检 ledger 的提交:

   ```powershell
   git log vX.Y.<上一个>..dev --oneline | Select-String -NotMatch 'chore\(review\): patrol ledger'
   ```

2. **bump 版本号**(后端不用改文件,tag 注入;前端两套模板 + **文档站导航徽章**一起改):
   - `web/package.json` 与 `web-react/package.json` 的 `version`
   - `web/package-lock.json` 与 `web-react/package-lock.json` 各两处:顶层 `version` + `packages[""].version`
   - **`site/.vitepress/config.ts`**：英文 nav 与中文（`zh`）nav **各一处**版本徽章 `{ text: 'X.Y.Z', link: 'https://github.com/Tenon-Net/TenonAdmin/blob/main/CHANGELOG.md' }`（文档站顶栏显示的版本号;漏了会跟实际发布的对不上——0.3.0 发布时就漏过一次）。agent 流程见 `skills/tenon-release.md`（`/tenon-release`）。
   - 核对无残留（PowerShell）：`Select-String -Path web/package*.json,web-react/package*.json -Pattern '"version": "X.Y.<旧>"'` 与 `Select-String -Path site/.vitepress/config.ts -Pattern "'X.Y.<旧>'"` 都应为空；`Select-String -Path site/.vitepress/config.ts -Pattern "text: 'X.Y.Z'"` 应正好 2 处。

3. **本地验绿**(CI 会再跑一遍,但先本地确认省得白打 tag;本机内存紧,**别并发**跑 vue-tsc 和 dotnet test,一次一个)。CI 的 `web-ci.yml`/`web-react-ci.yml` 在 test/build 前还跑 `lint`,本地一起过;两套模板的 Vitest 都使用 `pool: forks`，按 CPU 数量调整 worker、最多 4 个，避免 DOM 测试争用。React CI 保留 3 个 `--shard`，控制各进程的模块图与内存；本地低内存环境也按下面的分片命令验证:

   ```powershell
   Push-Location web; try { npm run lint; if ($LASTEXITCODE -ne 0) { throw 'Vue lint failed' }; npm test; if ($LASTEXITCODE -ne 0) { throw 'Vue tests failed' }; npm run build; if ($LASTEXITCODE -ne 0) { throw 'Vue build failed' } } finally { Pop-Location }
   Push-Location web-react; try { npm run lint; if ($LASTEXITCODE -ne 0) { throw 'React lint failed' }; 1..3 | ForEach-Object { npx vitest run --shard=$_/3; if ($LASTEXITCODE -ne 0) { throw "React tests failed (shard $_/3)" } }; npm run build; if ($LASTEXITCODE -ne 0) { throw 'React build failed' } } finally { Pop-Location }
   dotnet test backend/TenonAdmin.slnx -c Release; if ($LASTEXITCODE -ne 0) { throw '.NET tests failed' }
   ```

4. 提交:`chore(release): prepare X.Y.Z — changelog + frontend/site version bumps`。

## 二、发布(不可逆,合 `main` + 打 tag)

先确认 `main` 能干净快进(理想情况,`dev` 一路领先没分叉):

```powershell
git fetch origin
git merge-base --is-ancestor origin/main origin/dev
if ($LASTEXITCODE -eq 0) { Write-Host '可 ff' } else { Write-Host '有分叉，需真合并' }
```

然后:

```powershell
# 1. 推 dev
git push origin dev

# 2. main 快进到 dev；不重置本地分支
git fetch origin
if (git show-ref --verify --quiet refs/heads/main) { git switch main } else { git switch --track -c main origin/main }
if ((git rev-parse main) -ne (git rev-parse origin/main)) { throw 'Local main differs from origin/main; inspect it before merging.' }
git merge --ff-only origin/dev
git push origin main

# 3. 在当前 origin/main tip 打 tag 并推(← 这一步触发 backend-release 发布 nuget)
git fetch origin
$head = git rev-parse HEAD; $main = git rev-parse main; $originMain = git rev-parse origin/main
if (($head -ne $main) -or ($head -ne $originMain)) { throw 'Tag target is not the current origin/main tip.' }
git tag vX.Y.Z
git push origin vX.Y.Z
```

`--ff-only` 失败,说明有人直接改了 `main`(它有 `dev` 没有的提交):先 `git merge dev` 解冲突,确认版本号/CHANGELOG 没被顶回旧值,再推。

## 三、发布后

- 盯 `backend-release`:获取这次 run ID 后执行 `gh run watch <run-id> --exit-status`,或看 GitHub Actions 页直到完成。
- 它先跑 build + test + `dotnet new tenon-app` 冒烟,**全绿才推 nuget.org**。红了**不发包**——修完在 `dev` 上重来,删 tag 重打即可,包没出去,安全。
- 删错打的 tag(仅在 workflow 尚未成功发包前有意义):

  ```bash
  git tag -d vX.Y.Z
  git push origin :refs/tags/vX.Y.Z
  ```

- **核对 GitHub Release 说明文字**:`archive-openapi` job 用 `gh release create --generate-notes` 起草说明,这是 GitHub 按**已合并 PR** 拼的"What's Changed",不读 CHANGELOG.md——功能提交若是直接推 `dev`(这仓库常见),说明里就会漏掉,只剩 docs/CI 这类无关 PR。去 https://github.com/Tenon-Net/TenonAdmin/releases 核对一遍,对不上就用已发布 tag 中 CHANGELOG.md 的对应版本段落替换掉:

  ```bash
  (
    set -euo pipefail
    tag=vX.Y.Z
    version=${tag#v}
    changelog=$(git show "${tag}:CHANGELOG.md")
    release_body=$(awk -v header="## $version - " '
      index($0, header) == 1 { f=1; next }
      /^## / { f=0 }
      f
    ' <<< "$changelog")
    if [[ ! "$release_body" =~ [^[:space:]] ]]; then
      echo '未找到非空的版本说明，停止更新。' >&2
      exit 1
    fi
    notes_file=$(mktemp)
    trap 'rm -f "$notes_file"' EXIT
    printf '%s\n' "$release_body" > "$notes_file"
    gh release edit "$tag" --repo Tenon-Net/TenonAdmin --notes-file "$notes_file"
  )
  ```

- **同步 Gitee 发行版**：GitHub Release 说明核验后，按[第四节](#四github-与-gitee-发行版同步)同步 Gitee，并回读 API、检查公开页面。
- **文档站**:合 `main` 那一步如果带上了 `site/**` 的改动(包括上面 bump 的导航版本徽章),`docs` workflow 会自动触发部署——获取这次 `docs.yml` run ID 后执行 `gh run watch <run-id> --exit-status`,确认 lint/build/deploy 三步绿。它只在 push `main` 命中 `site/**` 路径时跑,漏改了版本徽章之后单独补提交,记得也要单独确认这一步跑绿。
- 发布成功后,两个前端 `package.json` 与文档站导航徽章已是新版本,`dev` 继续开发,下一版从新的 `## Unreleased` 攒起。

## 四、GitHub 与 Gitee 发行版同步

仓库固定为 GitHub [`Tenon-Net/TenonAdmin`](https://github.com/Tenon-Net/TenonAdmin) 和 Gitee [`tenon-net/TenonAdmin`](https://gitee.com/tenon-net/TenonAdmin)。Gitee 发行版命令显式指定 `--repo tenon-net/TenonAdmin`，避免从本地 GitHub remote 推断目标。

### 1. 准备 CLI 与登录

使用 `gh` 和官方 [Gitee CLI](https://github.com/oschina/gitee-cli)。首次安装 Gitee CLI 可运行 `npm install -g @gitee/gitee-cli`。在本机执行：

```bash
gh auth status
gitee auth status
gitee repo view tenon-net/TenonAdmin --json=full_name,permission
```

确认仓库查询成功、`full_name` 正确且具备写入/管理权限。Gitee 尚未登录时，在[私人令牌页面](https://gitee.com/profile/personal_access_tokens)创建具有 `projects` 权限的令牌，运行 `gitee auth login --hostname gitee.com` 并在本机交互输入。令牌保留在 CLI 的本机凭据配置中，不写入仓库、发布说明或聊天记录。缺少登录或仓库权限时，可以继续完成发布准备，但需在发布前补齐操作权限。

### 2. 核对仓库与标签同步

等待 Gitee 侧完成 GitHub 仓库同步，检查两边的 `main` 和本次 tag。以下示例使用 Bash / Git Bash，先把 `vX.Y.Z` 替换为已发布版本：

```bash
tag=vX.Y.Z
git ls-remote https://github.com/Tenon-Net/TenonAdmin.git refs/heads/main "refs/tags/$tag" "refs/tags/$tag^{}"
git ls-remote https://gitee.com/tenon-net/TenonAdmin.git refs/heads/main "refs/tags/$tag" "refs/tags/$tag^{}"
```

两边 `main` 应已同步，两边 tag 必须存在且指向同一发布提交。若是附注标签，比较 `refs/tags/<tag>^{}` 的提交 SHA；轻量标签直接比较 tag 的 SHA。缺失或不一致时，先在 Gitee 侧重新同步并核验，保留 GitHub 已发布的标签。仅补发历史版本时，`main` 可以已前进，仍以该 tag 的发布提交为准。

本地尚无该历史 tag 时，可先运行 `git fetch https://github.com/Tenon-Net/TenonAdmin.git "refs/tags/$tag:refs/tags/$tag"` 获取。若已有本地 tag 与发布源不同，停止检查，保留原引用。

### 3. 创建或补齐发行版

新发版先确认对应 `backend-release` 已成功。仅补齐已发布的历史版本时，若 Actions 记录已过保留期，可用现存公开 GitHub Release、两边 tag/提交和 NuGet 已发布版本等持久产物核验原发布，保留现有 tag 与包。

确认 GitHub Release 已公开且非草稿，正文与已发布 tag 中 CHANGELOG 的该版本段落一致，再读取标题和完整正文。以下变量沿用上一步的 `$tag`，`expected_sha` 必须与两边核验后的 tag 提交一致；读取失败或值无效时立即停止：

```bash
expected_sha=$(git rev-parse "${tag}^{commit}") || exit 1
[[ "$expected_sha" =~ ^([[:xdigit:]]{40}|[[:xdigit:]]{64})$ ]] || exit 1
gh release view "$tag" --repo Tenon-Net/TenonAdmin --json tagName,name,isDraft,isPrerelease,body || exit 1
release_name=$(gh release view "$tag" --repo Tenon-Net/TenonAdmin --json name --jq .name) || exit 1
release_body=$(gh release view "$tag" --repo Tenon-Net/TenonAdmin --json body --jq .body) || exit 1
if [[ ! "$release_name" =~ [^[:space:]] || ! "$release_body" =~ [^[:space:]] ]]; then
  echo '发行版标题或正文为空，先补齐 GitHub 发行说明。' >&2
  exit 1
fi
gitee api "/repos/tenon-net/TenonAdmin/releases/tags/$tag"
```

以下写入示例用于正式版。GitHub 的 `isPrerelease` 为 `true` 时，创建命令增加 `--prerelease`，更新命令改为 `--prerelease=true`。

第 1 步的仓库和权限检查通过，且该 tag 的发行版查询成功返回 JSON `null` 时，才创建记录。当前 CLI 对不存在的发行版会返回 `null` 且退出码为 0；读取失败或非预期响应应停止，不能视为记录缺失。`--target` 使用核验过的提交，已有标签保持原指向：

```bash
gitee release create --repo tenon-net/TenonAdmin --tag "$tag" --target "$expected_sha" --name "$release_name" --body "$release_body"
```

若已有发行版（包括只写了版本号的占位说明），先确认记录的 tag 和目标提交正确，再更新原记录：

```bash
gitee release edit "$tag" --repo tenon-net/TenonAdmin --name "$release_name" --body "$release_body" --prerelease=false
```

若目标提交不符，先检查仓库与标签同步。标签正确但发行版目标仍错误时，保留记录并报告缺口；CLI 的 `release edit` 不支持修改目标提交，删除后重建需另行授权，不能仅更新说明后宣布同步完成。

### 4. 回读与完成条件

```bash
gh release view "$tag" --repo Tenon-Net/TenonAdmin --json tagName,name,body,isDraft,isPrerelease
gitee api "/repos/tenon-net/TenonAdmin/releases/tags/$tag"
```

逐项核对版本 tag、标题、正文（忽略末尾换行）和正式版/预发布状态一致；Gitee 的目标提交与第 2 步核验的发布提交一致。随后打开 [GitHub 发行版](https://github.com/Tenon-Net/TenonAdmin/releases)和 [Gitee 发行版](https://gitee.com/tenon-net/TenonAdmin/releases)，确认版本和说明公开可见。

NuGet 包与 GitHub Release 的 `openapi.json` 继续使用已有发布产物。Gitee 同步失败时，报告具体缺口并补齐 Gitee 仓库或发行版记录，保留现有版本、标签和 NuGet 包。只有两边发行版核验通过，才能将本次发布报告为全部完成；仅补齐 Gitee 时无需重新构建、推 tag 或发包。

> 发布节奏与闸门的**为什么**在 [CHANGELOG.md](../CHANGELOG.md) 顶部;本页是**怎么做**的操作清单。

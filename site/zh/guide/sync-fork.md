# 同步上游更新（Fork）

只有通过 Fork 或克隆整套仓库来定制前端模板（Vue 或 React）的团队，才需要按这份流程同步上游更新。如果你的项目只是通过 NuGet 包集成后端内核，直接升级包版本即可，无需操作 Git 上游合并。

如果当初是通过 `degit` 等工具下载的纯文件快照，由于缺少 Git 提交历史，无法直接合并上游，需要对照[更新日志](/zh/changelog)手工迁移修复。无论采用哪种方式，合并代码后都需要核对接口契约并跑完验证，Git 合并无冲突并不代表运行时一定兼容。

## 1. Fork 仓库并配置上游地址

在 GitHub 上 Fork [Tenon-Net/TenonAdmin](https://github.com/Tenon-Net/TenonAdmin)，克隆到本地后添加官方仓库为 `upstream`：

```bash
git clone https://github.com/<你的用户名>/TenonAdmin.git
cd TenonAdmin
git remote add upstream https://github.com/Tenon-Net/TenonAdmin.git
git remote -v
```

确认输出中同时包含你自己的 `origin` 和官方的 `upstream`。后续命令均在仓库根目录执行。

## 2. 创建自己的业务分支

官方仓库中 `main` 为稳定发布分支，`dev` 为日常开发分支。建议从 `main` 或某个已发布的版本标签切出自己的业务分支，把业务改动都提交在业务分支上，避免直接改动 `main`：

```bash
git checkout -b my-product main
```

如果选择跟踪 `dev` 分支，需注意其中可能包含尚未定型或处于调整中的改动。

## 3. 拉取并合并上游更新

合并前先提交或暂存本地未完成的工作，阅读目标版本的[更新日志](/zh/changelog)，再执行拉取与合并：

```bash
git fetch upstream --tags
git merge upstream/main
```

如果只想升级到指定的发布版本，把 `upstream/main` 替换为对应的版本标签（例如 `v1.2.0`）。多人协作分支优先使用 `merge`；`rebase` 会改写提交历史，仅在团队明确约定时使用。

出现代码冲突时，先解决业务源码和配置冲突，再重新生成前端 API 类型，最后执行文末的验证清单。

## 4. 把代码冲突降到最低

### 把业务代码放在独立扩展目录

尽量把业务代码放在独立文件中，减少直接修改框架内置文件，可以大幅降低升级冲突概率。Vue 和 React 两套模板的推荐位置如下：

| 业务内容 | Vue 模板（`web/`） | React 模板（`web-react/`） |
| --- | --- | --- |
| 领域类型 | `web/src/types/<module>.ts` | `web-react/src/types/<module>.ts` |
| API 封装 | `web/src/api/<module>.ts` | `web-react/src/api/<module>.ts` |
| 业务多语言 | `web/src/locales/ext/<locale>/<module>.ts` | `web-react/src/locales/ext/<locale>/<module>.ts` |
| 业务页面 | `web/src/views/<module>/` | `web-react/src/views/<module>/` |

如果确实需要修改内置布局、状态管理或系统管理页面，尽量把改动集中并加上清晰注释，方便下次合并时判断是否仍需保留。React 页面开发约定也可参考[新增页面（React）](/zh/guide/frontend-page-react)。

### 冲突时直接重新生成 `schema.d.ts`

`schema.d.ts` 是根据后端 OpenAPI 自动生成的文件，合并冲突时不需要手工逐行比对。先启动包含你业务接口的后端，再任选一方结束冲突状态并重新生成：

```bash
# Vue 模板（正在执行 git merge 冲突解决时）
git checkout --ours web/src/api/schema.d.ts
npm --prefix web run gen:api
git add web/src/api/schema.d.ts

# React 模板
git checkout --ours web-react/src/api/schema.d.ts
npm --prefix web-react run gen:api
git add web-react/src/api/schema.d.ts
```

::: warning 注意 `merge` 与 `rebase` 中 `--ours` 的含义正好相反
- 执行 **`git merge`** 时，当前处于你的业务分支，`--ours` 代表**你的本地代码**，`--theirs` 代表刚拉下来的上游代码。
- 执行 **`git rebase`** 时，Git 会先把基准切到上游分支，再把你的提交一条条重放上去，因此此时 `--ours` 反而代表**上游代码**，`--theirs` 才是你自己的提交。

对 `schema.d.ts` 而言，由于下一步立刻会用 `gen:api` 全量覆盖，取哪一方只是为了解除冲突标记；但处理普通业务源码冲突时，切勿把 `merge` 里的 `--ours` 直接照搬到 `rebase` 中。
:::

## 5. 合并后验证清单

完成冲突解决并重新生成接口类型后，按以下顺序验证再提交合并结果：

1. **后端检查**：重新编译解决方案并运行业务相关的单元测试与集成测试。
2. **前端检查**：在所使用的前端目录（`web/` 或 `web-react/`）依次执行：

```bash
npm ci
npm run lint
npm run typecheck
npm run build
```

3. **契约检查**：确认重新生成的 `schema.d.ts` 同时包含上游新增接口与你的业务接口。
4. **运行冒烟**：启动前后端，登录测试菜单展示、普通用户权限控制、核心业务增删改查和文件上传是否全部正常。
5. **版本核对**：如果产品在登录页展示了版本号，核对对应前端 `package.json` 中的 `version` 字段是否符合你自己的发布版本策略。

如果你希望把通用修复或改进贡献回官方仓库，流程见[贡献指南](/zh/community/contributing)。

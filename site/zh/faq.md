# 常见问题

登录失败时，先确认自己的启动方式和初始密码来源；应用启动失败时，优先查看控制台报错中提到的配置项、数据库表或字段。下面整理了日常开发和部署中最常遇到的问题与排查入口。

## 首次启动该用什么账号密码登录？

超级管理员账号默认是 `superAdmin`，初始密码取决于启动方式：

- **本地克隆仓库运行 MinimalHost**：仓库中只提供 `appsettings.Development.json.example` 示例文件，真正的 `appsettings.Development.json` 已被 `.gitignore` 忽略。因此全新克隆后首次运行，默认会生成随机密码（见下一条）。如果想使用固定密码，可以把示例文件复制并改名为 `appsettings.Development.json`，填入 `Seed:AdminPassword`（仓库约定的本地开发值为 `Aa123456`，前端在开发模式下会自动预填该值）。配置完成后不再打印随机密码，控制台仅输出「已按配置创建超级管理员」。
- **零配置或生产环境首次启动（未配置 `Seed:AdminPassword`）**：系统会生成一个 16 位随机密码（已剔除 `0/O`、`1/l/I` 等易混淆字符），并以 `Warning` 级别在控制台用边框醒目打印。**该密码只在首次创建管理员账号那一次启动时显示**：

```text
╔══════════════════════════════════════════════════════╗
║  TenonAdmin 首次启动,已创建超级管理员                  ║
║  账号: superAdmin
║  密码: xxxxxxxxxxxxxxxx
║  此密码仅本次显示,请登录后立即修改!                    ║
╚══════════════════════════════════════════════════════╝
```

- **Docker Compose 演示环境（仓库根目录 `docker-compose.yml`）**：密码由环境变量 `TENON_ADMIN_PASSWORD` 控制，默认值为 `Tenon@123456`，可在同目录 `.env` 文件中覆盖。

在 CI 或自动化测试等需要固定密码的场景中，启动前配置 `Seed:AdminPassword` 即可：

```json
{
  "TenonAdmin": {
    "Seed": {
      "AdminAccount": "superAdmin",
      "AdminPassword": "你的密码"
    }
  }
}
```

留空时才会走随机生成逻辑。另外，初始账号种子只在 `sys_user` 表为空时执行一次；只要表里已有任意用户，修改该配置不会覆盖或重置已有账号的密码。

## 漏看了首次启动日志，找不回随机密码怎么办？

数据库只保存密码哈希，无法反推明文。具体处理方式要分清环境：

- **需要保留数据的环境（测试库、生产库）**：不要清空 `sys_user` 表，也不要删库。如果还有其他可用的管理员账号，直接登录后台重置密码；如果已无可用管理员，请先做好数据库备份，再由维护人员按安全流程执行账号恢复。
- **不需要保留数据的本地实验环境**：停止后端进程，删除本地 SQLite 数据库文件（如 `backend/samples/MinimalHost/data/` 下的 `.db` 文件），在 `appsettings.Development.json` 中配置好 `Seed:AdminPassword` 后重新启动即可重新初始化。

## 为什么仓库里没有 `appsettings.Development.json`？

它被 `.gitignore` 排除了，以防止开发者误把本地数据库连接串、JWT 密钥等敏感配置提交到代码仓库。

缺少这个文件并不影响运行：默认使用本地 SQLite，并自动建表和初始化基础数据。需要配置固定密码、连接本地 MySQL 或填写其他调试密钥时，从 `backend/samples/MinimalHost/appsettings.Development.json.example` 复制一份并改名即可。

## 换数据库、生成前端类型、跨域和部署问题去哪查？

下面这些高频问题都有对应的专题说明，按现象直接跳转查阅：

| 你遇到的问题或需求 | 对应文档 |
|---|---|
| 把默认 SQLite 切换成 MySQL / SqlServer / PostgreSQL | [快速开始：切换到正式数据库](/zh/guide/getting-started) |
| 同一个进程需要同时连接日志库或遗留业务库 | [配置多数据库连接](/zh/guide/multi-database) |
| `npm run gen:api` 报错或未生成新接口类型（需先启动后端） | [Vue 接口契约](/zh/frontend/api-contract) / [React 接口契约](/zh/frontend-react/api-contract) |
| 本地 `/api` 代理怎么工作、生产环境要不要配跨域（CORS） | [Vue 请求与错误处理](/zh/frontend/request) / [React 请求与错误处理](/zh/frontend-react/request) |
| `/health` 与 `/health/ready` 的区别、生产环境 `/openapi` 返回 404 | [生产配置与安全基线](/zh/guide/deployment/)与[健康检查与运维监控](/zh/backend/ops) |
| 多副本部署启动时报 `WorkerId` 冲突或缓存不同步 | [Docker 部署与多副本扩容](/zh/guide/deployment/docker) |
| 开启图形验证码、登录锁定或双因素认证（MFA） | [安全防护与多因素认证](/zh/backend/security-hardening) |

如果以上文档未能解决你的问题，可以在仓库的 [Issues](https://github.com/Tenon-Net/TenonAdmin/issues) 搜索关键词或提交新问题。提单时建议附上 .NET 与 Node.js 版本、`TenonAdmin:Database:DbType`、单实例还是多副本部署，以及脱敏后的报错堆栈，有助于更快定位原因。

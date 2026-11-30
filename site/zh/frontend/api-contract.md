# 响应契约与错误码

后端接口可能返回业务响应信封、ASP.NET 框架错误（ProblemDetails）或二进制文件流。前端在 `web/src/api/index.ts` 中通过 `unwrap` 和 `ApiError` 将这些差异收敛为统一的使用体验：调用成功直接返回强类型数据，失败统一抛出可翻译为中文或英文的错误对象。

## 响应解包：`unwrap` 与 `ApiError`

`npm run gen:api` 只生成 `src/api/schema.d.ts` 中的类型定义，具体的业务调用函数按领域封装在 `src/api/index.ts` 中。每个接口函数调用 `client.GET/POST/PUT/DELETE(...)` 后，会得到 `openapi-fetch` 返回的 `{ data, error, response }`，再统一交给 `unwrap<T>` 解包：

```ts
export class ApiError extends Error {
  code: number
  msgKey?: string
  args?: Record<string, unknown>
}

export function unwrap<T>(res: { data?: unknown; error?: unknown; response: Response }): T {
  const { data, error, response } = res
  if (error !== undefined && error !== null) {
    const env = error as Envelope
    if (typeof env.code === 'number') {
      throw new ApiError(env.code, env.msgKey, env.args, env.message)
    }
    const pd = error as { title?: string; detail?: string }
    throw new ApiError(response.status, undefined, undefined, pd.title ?? pd.detail ?? response.statusText)
  }
  if (!data || typeof data !== 'object') throw malformedResponse(response)
  const env = data as Envelope
  if (typeof env.code !== 'number') throw malformedResponse(response)
  if (env.code !== 0) {
    throw new ApiError(env.code, env.msgKey, env.args, env.message)
  }
  return env.data as T
}
```

`unwrap` 会妥善处理三种响应情况：

- **业务响应信封 `Result<T>`**：格式为 `{ code, msgKey, args, message, data }`。所有正常业务响应和业务级失败（如 401 令牌无效、403 无权限、429 限流或主动抛出的业务异常）都采用这种格式。`code === 0` 时返回 `data`，否则抛出携带 `code`、`msgKey`、`args` 的 `ApiError`。
- **框架错误 `ProblemDetails`**：格式为 `{ title, detail, ... }`，不包含数字 `code`。通常出现在请求尚未进入业务代码就被框架拦截的场景，例如模型绑定校验失败（400）或未捕获异常（500）。`unwrap` 会用 HTTP 状态码搭配 `title`/`detail` 构造 `ApiError`。
- **响应格式异常**：当响应体不是对象或缺少数字 `code` 时，说明实际响应偏离了接口契约，`unwrap` 会直接抛出 `Malformed API response`，尽早暴露问题，防止下游拿着 `undefined` 继续执行。

### 文件下载响应

Excel 导出、文件下载等二进制接口返回的不是 JSON 信封，因此需要传入 `parseAs: 'blob'` 并由 `unwrapDownload` 处理。即使后端对某些导出业务失败（例如导出行数超限）返回了 HTTP 200 加 JSON 错误信封，`unwrapDownload` 也会检查 `content-type` 和响应体首字节，将其识别为 `ApiError` 抛出，避免把错误 JSON 当成文件触发下载。

### 视图层标准写法

在页面组件里调用 API 时，只需按常规 `try / catch` 处理并用 `translateError` 翻译错误信息：

```ts
import { userApi } from '@/api'
import { translateError } from '@/utils/error'

try {
  await userApi.remove(id)
} catch (err) {
  message.error(translateError(err))
}
```

::: tip 业务项目新增 API 模块的推荐方式
在基于模板开发的业务项目中，建议将自定义业务接口新建在独立文件里（例如 `src/api/order.ts`），从 `@/api/client` 引入 `client`，从 `@/api` 引入 `unwrap`、`ApiError`、`pageParams` 和 `toPage`。这样能避免直接改动内置的 `src/api/index.ts`，在后续同步上游模板更新时减少合并冲突。
:::

## 分页辅助：`pageParams` 与 `toPage`

为了避免在每个分页接口里重复写字段名映射，系统提供了两个分页辅助函数：

```ts
export const pageParams = (p: { page: number; pageSize: number }) => ({
  Current: p.page,
  Size: p.pageSize,
})

export function toPage<T>(res: Parameters<typeof unwrap>[0]): { items: T[]; total: number } {
  const p = unwrap<PagedList<T>>(res)
  if (!p || typeof p !== 'object' || !Array.isArray(p.items) || typeof p.total !== 'number') {
    throw new ApiError(res.response.status, undefined, undefined, 'Malformed paged API response')
  }
  return { items: p.items, total: p.total }
}
```

- **请求参数转换**：将前端常用的 `{ page, pageSize }` 转为后端分页参数约定的 PascalCase `{ Current, Size }`，通过 `...pageParams(p)` 展开到强类型的查询参数对象中，与业务筛选字段并列传递。
- **响应结果转换**：解包后端的 `PagedList<T>` 并校验 `items` 与 `total` 的结构，返回 `{ items, total }`，直接满足 ProTable `fetcher` 的数据结构要求。

## 64 位整数主键：`ApiId`

后端实体的主键类型为 `long`（64 位整数）。虽然默认雪花算法生成的 ID 通常仍在 JavaScript 安全整数范围内，但后端的 MVC 和 SignalR 统一使用 `JavaScriptSafeInt64Converter` 做兼容保护：在安全整数范围内序列化为 JSON 数字，超出范围时自动序列化为十进制字符串；反序列化时同时接受数字和字符串两种格式。因此 OpenAPI 会将 `long` 生成为 `number | string`。

前端在 `src/types/api.ts` 中统一定义了 `export type ApiId = number | string`。处理主键时请遵循以下约定：

- **不要强制转成 `number`**：拿到字符串形式的 ID 后，切勿调用 `Number()`、`parseInt()` 或一元 `+`，否则超出安全整数范围时会丢失低位精度。
- **路径与参数原样透传**：传给 `openapi-fetch` 路径参数或拼接 Vue Router 路由时，直接原样传递。
- **从 URL 查询参数解析 ID**：使用 `src/utils/id.ts` 提供的 `parseQueryApiId(value)`。它只接受正十进制数字字符串，能安全表示为整数时还原为 `number`，超出范围时保留原字符串，无效输入返回 `undefined`。

## 错误码与多语言翻译

TenonAdmin 的错误处理遵循一条核心原则：**后端只返回数字错误码和翻译键（`msgKey`），不返回翻译后的用户文案**。本地化文案统一由前端根据当前语言环境查找和渲染，使后端逻辑与前端语言切换彻底解耦。

所有业务错误码定义在 `backend/src/TenonAdmin.Core/ErrorCode.cs`，每个枚举成员通过 `[MsgKey("...")]` 标注对应的点分翻译键：

```csharp
/// <summary>文件超过大小上限；args 可携带 maxSizeMb</summary>
[MsgKey("error.file.tooLarge")]
FileTooLarge = 44002,
```

运行时 `ErrorCodeExtensions.GetMsgKey()` 会读取该特性并缓存结果。如果某个错误码漏标了 `[MsgKey]`，会自动回退为 `error.code.{数值}`（例如 `error.code.44099`），不会导致运行期报错。

前端在 `src/locales/zh-CN.ts` 与 `src/locales/en-US.ts` 的 `error` 命名空间下维护对应的多语言文案：

```ts
// src/locales/zh-CN.ts
error: {
  _fallback: '操作失败，请稍后重试',
  file: {
    tooLarge: '文件超出大小限制',
  },
}
```

最终的翻译由 `web/src/utils/error.ts` 中的 `translateError(err)` 完成，它会按以下优先级依次尝试匹配（均为纯本地查找，不发网络请求）：

1. **传入纯数字错误码**（如 Excel 导入预览中的单元格错误 `CellError.code`）：查询内置映射表 `CODE_MSG_KEY` 对应的语言键。
2. **传入 `ApiError`**：
   - 优先检查 `err.args?.reason` 对应的细分业务键（例如工作流设计器、监控、详情中的节点错误，并支持带参数插值）；
   - 其次检查 `err.msgKey` 在当前语言包中是否存在（`i18n.global.te(err.msgKey)`），命中则返回对应译文；
   - 若缺失 `msgKey`，则按 `err.code` 查找 `CODE_MSG_KEY` 兜底；
   - 仍未命中时退回 `err.message`。
3. **普通 `Error` 实例**：直接返回 `err.message`。
4. **最终兜底**：返回 `t('error._fallback')`（即「操作失败，请稍后重试」）。

以 `FileTooLarge`（`44002`）为例，完整链路为：后端抛出 `AdminException(ErrorCode.FileTooLarge)` → 响应信封携带 `code: 44002`、`msgKey: "error.file.tooLarge"` → 前端 `unwrap` 抛出 `ApiError` → `translateError` 命中 `zh-CN.ts` 中的 `error.file.tooLarge` → 界面提示「文件超出大小限制」。

::: warning 新增错误码必须前后端同步补齐
在后端 `ErrorCode.cs` 中新增带 `[MsgKey]` 的错误码后，必须同步在前端的 `zh-CN.ts` 和 `en-US.ts` 中添加对应的翻译键。如果漏配，运行期界面会直接把原始 `msgKey` 字符串弹给用户，同时后端的 `ErrorCodeLocaleConsistencyTests` 自动化测试也会直接失败。
:::

## 同步后端接口契约

修改后端接口路径、查询参数或 DTO 后，先启动后端服务，再在仓库根目录执行：

```bash
npm --prefix web run gen:api
```

该命令由 Node 进程执行 `web/scripts/gen-api.mjs`，直接从 `${TENON_API_TARGET}/openapi/v1.json`（默认 `http://localhost:5100/openapi/v1.json`）拉取最新 OpenAPI 文档并覆盖生成 `web/src/api/schema.d.ts`。由于拉取发生在 Node 进程中，不受浏览器 CORS 限制；若后端运行在其他端口或主机上，直接设置 `TENON_API_TARGET` 环境变量即可。

同步完成后，运行类型检查即可立刻定位需要适配的调用方：

```bash
npm --prefix web run typecheck
```

确认一次接口联调完整的标准是：生成的 `schema.d.ts` 已包含最新契约、前端 `typecheck` 全部通过、正常请求返回带 `code: 0` 的信封且能正确解包、触发一次业务错误时界面展示的是翻译后的提示而非原始 `msgKey` 或 `Malformed API response`。

关于多语言词典的组织方式，请看 [国际化](/zh/frontend/i18n)；关于后端如何组装统一响应信封与执行请求管线，请看 [请求管线](/zh/backend/request-pipeline)。

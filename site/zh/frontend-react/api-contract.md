# 响应契约与错误码

后端响应统一遵循结构化信封或 ASP.NET Core 标准的 `ProblemDetails`。`web-react/` 在 `src/api/index.ts` 中提供了 `unwrap`、`ApiError`、`pageParams`、`toPage` 四个工具，把不同形态的 HTTP 响应收敛成两种结果：直接可用的强类型数据，或者可被统一翻译为多语言提示的 `ApiError`。

## 解包响应：`unwrap` 与 `ApiError`

`openapi-fetch` 的每次调用都会返回 `{ data, error, response }`。`web-react/src/api/index.ts` 中的绝大多数接口函数都以 `.then((r) => unwrap<T>(r))` 收尾：

```ts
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

`unwrap` 同时兼容后端的两类响应格式：

- **业务统一信封（`Result<T>`）**：结构为 `{ code, msgKey, args, message, data }`。2xx 正常响应以及 401、403、429 等业务拦截都采用这种格式。`code === 0` 时返回 `env.data`，否则抛出携带 `code`、`msgKey`、`args` 的 `ApiError`。
- **框架级 `ProblemDetails`**：结构为 `{ title, detail, ... }`（不含数字 `code`），通常出现在模型校验失败（400）或未处理服务端异常（500）。`unwrap` 会用 HTTP 状态码和 `title`/`detail` 包装成 `ApiError`。
- **契约异常兜底**：如果响应体不是对象或缺少数字 `code`，直接抛出 `Malformed API response`，防止把非法结构当业务数据交给页面。

文件下载（如导出 Excel）由于返回二进制流，不使用 `unwrap`，而是通过 `parseAs: 'blob'` 搭配内部的 `unwrapDownload` 处理：如果后端返回业务失败的 JSON 信封（例如导出行数超限），会自动解析并抛出 `ApiError`，避免把错误 JSON 当成 `.xlsx` 文件下载下来。

### `ApiError` 结构与页面捕获

```ts
export class ApiError extends Error {
  code: number
  msgKey?: string
  args?: Record<string, unknown>
  constructor(code: number, msgKey?: string, args?: Record<string, unknown>, message?: string) {
    super(message ?? msgKey ?? `Error ${code}`)
    this.name = 'ApiError'
    this.code = code
    this.msgKey = msgKey
    this.args = args
  }
}
```

在页面组件中捕获并展示错误提示的标准写法：

```tsx
import { App } from 'antd'
import { userApi } from '@/api'
import { translateError } from '@/utils/error'

const { message } = App.useApp()

async function handleRemove(id: ApiId) {
  try {
    await userApi.remove(id)
    message.success(t('common.deleteSuccess'))
  } catch (e) {
    message.error(translateError(e))
  }
}
```

## 分页转换与自定义业务 API

为了让表格分页查询写法保持一致，`web-react/src/api/index.ts` 导出了两个分页辅助函数：

```ts
export const pageParams = (p: { page: number; pageSize: number }) => ({
  Current: p.page,
  Size: p.pageSize,
})

export function toPage<T>(res: Parameters<typeof unwrap>[0]): { items: T[]; total: number } {
  const p = unwrap<PagedList<T>>(res)
  if (!Array.isArray(p.items) || typeof p.total !== 'number') {
    throw new ApiError(res.response.status, undefined, undefined, 'Malformed paged API response')
  }
  return { items: p.items, total: p.total }
}
```

- **请求参数转换**：`pageParams` 把前端常用的 `{ page, pageSize }` 转成后端分页查询使用的 `{ Current, Size }`，方便直接展开到查询对象里。
- **分页结果转换**：`toPage` 先解包并校验 `items` 和 `total` 的类型，再返回 `{ items, total }`，直接对接 `<DataTable>` 的 `fetcher` 约定。

### 编写业务模块自己的 API 文件

`src/api/index.ts` 存放内置系统模块的接口定义，会随上游版本更新。新增业务模块时，建议在 `src/api/` 下新建独立文件（例如 `src/api/order.ts`），复用 `@/api` 导出的工具函数与客户端：

```ts
import { client } from '@/api/client'
import { pageParams, toPage, unwrap } from '@/api'

export interface OrderItem {
  id: string | number
  orderNo: string
  status: number
}

export const orderApi = {
  page: (p: { page: number; pageSize: number; keyword?: string }) =>
    client
      .GET('/api/v1/order/page', {
        params: { query: { ...pageParams(p), Keyword: p.keyword } },
      })
      .then((r) => toPage<OrderItem>(r)),

  remove: (id: string | number) =>
    client
      .DELETE('/api/v1/order/{id}', { params: { path: { id } } })
      .then((r) => unwrap<void>(r)),
}
```

## 处理 64 位整数主键（`ApiId`）

后端主键类型为 C# 的 `long`。为了兼容超出 JavaScript 安全整数范围（`Number.MAX_SAFE_INTEGER`）的大整数，后端序列化器在安全范围内输出 JSON 数字，超出范围时输出十进制字符串，接收参数时两种格式都兼容。

在 `web-react/` 中，所有主键类型统一定义为 `ApiId = number | string`（位于 `src/types/api.ts`）。开发业务代码时需遵守以下约定：

- **禁止强制转数字**：拿到 `string` 类型的 ID 后，不要调用 `Number(id)`、`parseInt(id)` 或一元 `+id`，否则超出安全整数时会静默丢失精度。
- **原样透传**：传给 `openapi-fetch` 的路径参数、查询参数或请求体时原样传递；拼接路由路径（如详情页 `/system/user/${id}/detail`）时直接做字符串插值。
- **从 URL 读取**：`useParams()` 和 `URLSearchParams` 读取到的 ID 本身就是字符串，直接作为 `ApiId` 使用即可。

## 错误码到多语言文案的映射

TenonAdmin 的前后端约定十分明确：**后端只返回数字错误码和翻译键，不返回本地化文案**，所有面向用户的错误提示统一在前端翻译。

后端在 `backend/src/TenonAdmin.Core/ErrorCode.cs` 中定义业务错误码，并用 `[MsgKey("...")]` 标注点分路径：

```csharp
[MsgKey("error.file.tooLarge")]
FileTooLarge = 44002,
```

未标注 `[MsgKey]` 的枚举值会自动回退为 `error.code.{数值}`（例如 `error.code.44099`）。

前端在 `web-react/src/locales/zh-CN.ts` 和 `en-US.ts` 的 `error` 命名空间下维护对应的翻译文案（业务项目自定义的错误码可放入 `src/locales/ext/<locale>/error.ts`，无需修改内置文件）：

```ts
// src/locales/zh-CN.ts
error: {
  _fallback: '操作失败，请稍后重试',
  file: {
    tooLarge: '文件超出大小限制',
  },
}
```

### `translateError(err)` 翻译规则

`web-react/src/utils/error.ts` 的 `translateError` 负责把任意错误转换成可直接展示的字符串：

1. 如果传入的是纯数字错误码（例如 Excel 导入单元格校验错误），查内部映射表 `CODE_MSG_KEY` 对应的翻译键；
2. 如果传入的是 `ApiError`：
   - 优先检查工作流等携带 `args.reason` 的细分错误键；
   - 其次检查 `err.msgKey`，若 `te(err.msgKey)` 为真则返回 `t(err.msgKey)`；
   - 若无 `msgKey` 但 `err.code` 命中 `CODE_MSG_KEY`，则按数字码翻译；
   - 否则退回后端附带的原始 `err.message`；
3. 如果传入的是普通 `Error` 实例，返回 `err.message`；
4. 以上都不命中时，返回通用兜底文案 `t('error._fallback')`。

其中 `te(key)` 是 `web-react/src/locales/index.ts` 封装的辅助函数：它除了检查键是否存在，还会确认解析结果是字符串而不是嵌套对象，防止后端传回某个命名空间前缀（如 `error.auth`）时把 i18next 的调试提示展示给用户。

::: warning 新增后端错误码时记得同步补齐前端文案
当后端新增一个 `ErrorCode` 并标注 `[MsgKey("error.order.closed")]` 后，如果忘记在前端中英文词典里补充 `error.order.closed`，`translateError` 会退回展示原始的 `error.order.closed` 字符串。请把新增后端错误码和补齐前端翻译键作为同一次开发任务一起完成，并在联调时主动触发一次报错确认页面展示正常。
:::

## 同步最新后端契约

后端增改接口或 DTO 后，保持后端服务运行，在 `web-react/` 目录下执行：

```bash
npm run gen:api
```

脚本 `web-react/scripts/gen-api.mjs` 默认从 `http://localhost:5100/openapi/v1.json` 拉取契约并覆盖写入 `src/api/schema.d.ts`。后端运行在其他地址时，通过 `TENON_API_TARGET` 指定地址即可。由于该命令由 Node 直接请求后端，不受浏览器 CORS 策略限制。

生成完毕后执行 `npm run typecheck`，即可第一时间发现因后端字段变更引发的前端类型不匹配。后端统一信封与异常过滤器的实现细节见[后端架构](/zh/backend/architecture)与[请求管线](/zh/backend/request-pipeline)。

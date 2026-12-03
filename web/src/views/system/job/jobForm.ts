import {
  JobConcurrencyMode, JobHandlerKind, JobLogMode, JobMisfireStrategy, JobTriggerKind,
  type JobInput, type SysJob,
} from '@/types/api'

export interface KvItem {
  id: number
  key: string
  value: string
}

export interface JobForm {
  code: string
  name: string
  remark: string
  triggerKind: JobTriggerKind
  cronExpression: string
  intervalSeconds: number | null
  oneShotTime: string | null
  startTime: string | null
  endTime: string | null
  misfireStrategy: JobMisfireStrategy
  concurrencyMode: JobConcurrencyMode
  logMode: JobLogMode
  handlerKind: JobHandlerKind
  handlerName: string
  /** 编译类自定义属性包(键值对 UI,提交时装成 properties 对象)。 */
  props: KvItem[]
  httpUrl: string
  httpMethod: string
  headers: KvItem[]
  httpBody: string
  successStatuses: string
  sqlText: string
  timeoutSeconds: number
  retryCount: number
  retryIntervalSeconds: number
  failAlertThreshold: number
  alertByNotice: boolean
  alertEmails: string
}

let kvSeq = 0

/** 生成带稳定数值键的键值对项(供 v-for :key 使用,避免按索引删除中间项时 DOM 错位)。 */
export function createKvItem(key = '', value = ''): KvItem {
  return { id: ++kvSeq, key, value }
}

export function blankJobForm(): JobForm {
  return {
    code: '',
    name: '',
    remark: '',
    // 给个能跑的默认值(每天零点),不留空:CronEditor 的各段控件本来就带默认选中,
    // 留空会让新增表单"看着填好了"却因必填校验存不下,而且预览区在用户动手之前一直不出现。
    triggerKind: JobTriggerKind.Cron,
    cronExpression: '0 0 0 * * ?',
    intervalSeconds: 60,
    oneShotTime: null,
    startTime: null,
    endTime: null,
    misfireStrategy: JobMisfireStrategy.Skip,
    concurrencyMode: JobConcurrencyMode.SerialSkip,
    logMode: JobLogMode.Always,
    handlerKind: JobHandlerKind.Compiled,
    handlerName: '',
    props: [],
    httpUrl: '',
    httpMethod: 'GET',
    headers: [],
    httpBody: '',
    successStatuses: '',
    sqlText: '',
    timeoutSeconds: 0,
    retryCount: 0,
    retryIntervalSeconds: 30,
    failAlertThreshold: 0,
    alertByNotice: true,
    alertEmails: '',
  }
}

/** 该行动过任一高级项?动过就默认展开,免得用户觉得"我配过的东西不见了"。 */
export function hasAdvancedJob(r: SysJob): boolean {
  return !!r.startTime || !!r.endTime
    || r.misfireStrategy !== JobMisfireStrategy.Skip
    || r.concurrencyMode !== JobConcurrencyMode.SerialSkip
    || (r.logMode ?? JobLogMode.Always) !== JobLogMode.Always
    || r.timeoutSeconds > 0 || r.retryCount > 0 || r.retryIntervalSeconds !== 30
    || r.failAlertThreshold > 0 || !r.alertByNotice || !!r.alertEmails
}

/** 后端 date-time 可能带小数秒,砍到秒级正好喂 n-date-picker 的 formatted-value。 */
const toLocal = (s?: string | null) => (s ? s.slice(0, 19) : null)

/** 任务行 → 表单编辑态。 */
export function jobRowToForm(r: SysJob): JobForm {
  const next = blankJobForm()
  let props: Record<string, string | null> = {}
  try {
    props = JSON.parse(r.propsJson || '{}') as Record<string, string | null>
  } catch {
    // 属性包坏 JSON:别让编辑崩,当空包处理
  }
  next.code = r.code
  next.name = r.name
  next.remark = r.remark ?? ''
  next.triggerKind = r.triggerKind
  next.cronExpression = r.cronExpression ?? ''
  next.intervalSeconds = r.intervalSeconds ?? 60
  next.oneShotTime = toLocal(r.oneShotTime)
  next.startTime = toLocal(r.startTime)
  next.endTime = toLocal(r.endTime)
  next.misfireStrategy = r.misfireStrategy
  next.concurrencyMode = r.concurrencyMode
  next.logMode = r.logMode ?? JobLogMode.Always
  next.handlerKind = r.handlerKind
  next.timeoutSeconds = r.timeoutSeconds
  next.retryCount = r.retryCount
  next.retryIntervalSeconds = r.retryIntervalSeconds
  next.failAlertThreshold = r.failAlertThreshold
  next.alertByNotice = r.alertByNotice
  next.alertEmails = r.alertEmails ?? ''

  if (r.handlerKind === JobHandlerKind.Http) {
    next.httpUrl = props.url ?? ''
    next.httpMethod = (props.method ?? 'GET').toUpperCase()
    next.httpBody = props.body ?? ''
    next.successStatuses = props.successStatuses ?? ''
    // headers 值已被后端掩码成 ********;原样回传 = 不改,改了哪条就生效哪条
    let headers: Record<string, string | null> = {}
    try {
      const parsed = JSON.parse(props.headers || '{}') as unknown
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed))
        headers = parsed as Record<string, string | null>
    } catch {
      // headers 整体被掩码(非 JSON)时无从回填,置空
    }
    next.headers = Object.entries(headers).map(([k, v]) => createKvItem(k, v ?? ''))
  } else if (r.handlerKind === JobHandlerKind.Sql) {
    next.sqlText = props.sql ?? ''
  } else {
    next.handlerName = r.handlerName
    next.props = Object.entries(props).map(([k, v]) => createKvItem(k, v ?? ''))
  }
  return next
}

/** 表单态 → JobInput:按载荷类型装 properties;HTTP 的 headers 序列化成 JSON 字符串子键。 */
export function jobFormToInput(form: JobForm): JobInput {
  const properties: Record<string, string> = {}
  if (form.handlerKind === JobHandlerKind.Http) {
    properties.url = form.httpUrl.trim()
    properties.method = form.httpMethod
    const headers: Record<string, string> = {}
    for (const kv of form.headers) if (kv.key.trim()) headers[kv.key.trim()] = kv.value
    if (Object.keys(headers).length) properties.headers = JSON.stringify(headers)
    if (form.httpBody.trim()) properties.body = form.httpBody
    if (form.successStatuses.trim()) properties.successStatuses = form.successStatuses.trim()
  } else if (form.handlerKind === JobHandlerKind.Sql) {
    properties.sql = form.sqlText
  } else {
    for (const kv of form.props) if (kv.key.trim()) properties[kv.key.trim()] = kv.value
  }
  return {
    code: form.code.trim(),
    name: form.name.trim(),
    handlerKind: form.handlerKind,
    // HTTP/SQL 的处理器名由服务端固定填内置处理器,这里传空即可
    handlerName: form.handlerKind === JobHandlerKind.Compiled ? form.handlerName : '',
    properties,
    triggerKind: form.triggerKind,
    cronExpression: form.triggerKind === JobTriggerKind.Cron ? form.cronExpression.trim() : null,
    intervalSeconds: form.triggerKind === JobTriggerKind.Interval ? form.intervalSeconds : null,
    oneShotTime: form.triggerKind === JobTriggerKind.OneShot ? form.oneShotTime : null,
    startTime: form.startTime || null,
    endTime: form.endTime || null,
    misfireStrategy: form.misfireStrategy,
    concurrencyMode: form.concurrencyMode,
    logMode: form.logMode,
    timeoutSeconds: form.timeoutSeconds,
    retryCount: form.retryCount,
    retryIntervalSeconds: form.retryIntervalSeconds,
    failAlertThreshold: form.failAlertThreshold,
    alertByNotice: form.alertByNotice,
    alertEmails: form.alertEmails.trim() || null,
    remark: form.remark.trim() || null,
  }
}

/** 触发描述:cron 原文 /「每 N 秒」/ 一次性时刻。 */
export function formatTriggerText(
  r: Pick<SysJob, 'triggerKind' | 'cronExpression' | 'intervalSeconds' | 'oneShotTime'>,
  t: (key: string, args?: Record<string, unknown>) => string,
): string {
  switch (r.triggerKind) {
    case JobTriggerKind.Interval:
      return t('job.trigger.everySeconds', { n: r.intervalSeconds ?? 0 })
    case JobTriggerKind.OneShot:
      return (r.oneShotTime ?? '').slice(0, 19).replace('T', ' ') || '—'
    default:
      return r.cronExpression || '—'
  }
}

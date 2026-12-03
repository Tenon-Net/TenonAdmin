import { describe, expect, it } from 'vitest'
import {
  JobConcurrencyMode, JobHandlerKind, JobLogMode, JobMisfireStrategy, JobStatus, JobTriggerKind,
  type SysJob,
} from '@/types/api'
import {
  blankJobForm, createKvItem, formatTriggerText, hasAdvancedJob, jobFormToInput, jobRowToForm,
} from './jobForm'

function makeRow(patch: Partial<SysJob> = {}): SysJob {
  return {
    id: 1,
    code: 'demo',
    name: '演示任务',
    handlerKind: JobHandlerKind.Compiled,
    handlerName: 'App.DemoJob',
    propsJson: null,
    triggerKind: JobTriggerKind.Cron,
    cronExpression: '0 0 0 * * ?',
    intervalSeconds: null,
    oneShotTime: null,
    startTime: null,
    endTime: null,
    misfireStrategy: JobMisfireStrategy.Skip,
    concurrencyMode: JobConcurrencyMode.SerialSkip,
    logMode: JobLogMode.Always,
    status: JobStatus.Ready,
    nextRunTime: null,
    lastRunTime: null,
    numberOfRuns: 0,
    numberOfErrors: 0,
    consecutiveErrors: 0,
    timeoutSeconds: 0,
    retryCount: 0,
    retryIntervalSeconds: 30,
    failAlertThreshold: 0,
    alertByNotice: true,
    alertEmails: null,
    isSystem: false,
    remark: null,
    ...patch,
  }
}

describe('Vue jobForm 纯映射逻辑', () => {
  it('createKvItem 生成单调递增且互异的稳定键', () => {
    const a = createKvItem('k1', 'v1')
    const b = createKvItem('k2', 'v2')
    expect(b.id).toBeGreaterThan(a.id)
  })

  it('HTTP 行回填与提交无损保留掩码 headers 及日志策略', () => {
    const row = makeRow({
      handlerKind: JobHandlerKind.Http,
      logMode: JobLogMode.FailureOnly,
      propsJson: JSON.stringify({
        url: 'https://api.example.com/health',
        method: 'post',
        headers: '{"Authorization":"********"}',
        body: '{"ok":true}',
        successStatuses: '200,204',
      }),
    })
    const form = jobRowToForm(row)
    expect(form.httpMethod).toBe('POST')
    expect(form.logMode).toBe(JobLogMode.FailureOnly)
    expect(form.headers).toHaveLength(1)
    expect(form.headers[0]?.value).toBe('********')

    const input = jobFormToInput(form)
    expect(input.logMode).toBe(JobLogMode.FailureOnly)
    expect(input.handlerName).toBe('')
    expect(input.properties).toEqual({
      url: 'https://api.example.com/health',
      method: 'POST',
      headers: '{"Authorization":"********"}',
      body: '{"ok":true}',
      successStatuses: '200,204',
    })
  })

  it('hasAdvancedJob 识别日志策略及其他高级选项变更', () => {
    expect(hasAdvancedJob(makeRow())).toBe(false)
    expect(hasAdvancedJob(makeRow({ logMode: JobLogMode.SkipWhenIdle }))).toBe(true)
    expect(hasAdvancedJob(makeRow({ failAlertThreshold: 3 }))).toBe(true)
  })

  it('触发字段按当前类型清理无关字段并格式化展示文案', () => {
    const form = blankJobForm()
    form.code = 't-int'
    form.name = '间隔任务'
    form.triggerKind = JobTriggerKind.Interval
    form.intervalSeconds = 15
    const input = jobFormToInput(form)
    expect(input.intervalSeconds).toBe(15)
    expect(input.cronExpression).toBeNull()

    const t = (k: string, args?: Record<string, unknown>) => `${k}:${JSON.stringify(args ?? {})}`
    expect(formatTriggerText(makeRow({ triggerKind: JobTriggerKind.Interval, intervalSeconds: 15 }), t))
      .toBe('job.trigger.everySeconds:{"n":15}')
  })
})

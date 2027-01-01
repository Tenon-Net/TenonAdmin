<script setup lang="ts">
// 定时任务(G7)= ProTable(列表/搜索/分页)+ FormContainer 四分节表单(基本/触发/载荷/失败处理)。
// 状态列走专用启停端点(非全量 update);Panic 行开关旁加红 tag(悬浮出连败次数),重新启用即清连败恢复调度;
// Completed(一次性已跑完/过生效窗口)没有未来时刻,后端拒绝恢复(47010),故只给只读 tag 不给开关。
// 属性包在表单里是键值对 UI,提交时组装成 properties 对象;HTTP 的 headers 子键值对序列化成 JSON 字符串
// 放 properties.headers——读取时后端把 headers 值掩码成 ********,不改就原样回传即"不改"。
import { h, reactive, ref, shallowRef, useTemplateRef } from 'vue'
import {
  NButton, NSpace, NTag, NTooltip, NPopconfirm, NForm, NInput, NInputNumber,
  NRadioGroup, NRadio, NSelect, NSwitch, NDatePicker,
  NGrid, NFormItemGi, NCollapse, NCollapseItem,
  useMessage, type FormInst, type FormRules,
} from 'naive-ui'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ProTable, type ProTableColumn, type ProTableInst } from 'tenon-naive-pro-table'
import AppIcon from '@/components/AppIcon.vue'
import FormContainer from '@/components/FormContainer/index.vue'
import StatusSwitch from '@/components/StatusSwitch/index.vue'
import CronEditor from '@/components/CronEditor/index.vue'
import { useConfirm } from '@/composables/useConfirm'
import { useBatchDelete } from '@/composables/useBatchDelete'
import { useAuthStore } from '@/stores/auth'
import { jobApi } from '@/api'
import { translateError } from '@/utils/error'
import {
  JobConcurrencyMode, JobHandlerKind, JobLogMode, JobMisfireStrategy, JobStatus, JobTriggerKind,
  type ApiId, type SysJob,
} from '@/types/api'
import {
  blankJobForm, createKvItem, formatTriggerText, hasAdvancedJob, jobFormToInput, jobRowToForm,
  type JobForm,
} from './jobForm'

const { t } = useI18n()
const message = useMessage()
const router = useRouter()
const { run, confirm } = useConfirm()
const authStore = useAuthStore()
const tableRef = useTemplateRef<ProTableInst<SysJob>>('tableRef')
const { checkedKeys, hasSelection, run: batchDelete } = useBatchDelete({
  remove: jobApi.batchRemove,
  refresh: () => tableRef.value?.refresh(),
  successMsg: t('job.deleted'),
})

// ── 列 ──
const handlerKindOptions = [
  { label: () => t('job.handler.compiled'), value: JobHandlerKind.Compiled, tagType: 'info' as const },
  { label: () => t('job.handler.http'), value: JobHandlerKind.Http, tagType: 'success' as const },
  { label: () => t('job.handler.sql'), value: JobHandlerKind.Sql, tagType: 'warning' as const },
]
const statusOptions = [
  { label: () => t('job.status.ready'), value: JobStatus.Ready, tagType: 'success' as const },
  { label: () => t('job.status.paused'), value: JobStatus.Paused, tagType: 'default' as const },
  { label: () => t('job.status.completed'), value: JobStatus.Completed, tagType: 'default' as const },
  { label: () => t('job.status.panic'), value: JobStatus.Panic, tagType: 'error' as const },
]

const statusTagType = { [JobStatus.Ready]: 'success', [JobStatus.Paused]: 'default', [JobStatus.Completed]: 'default', [JobStatus.Panic]: 'error' } as const
const statusText = (s: JobStatus) =>
  t(s === JobStatus.Ready ? 'job.status.ready' : s === JobStatus.Paused ? 'job.status.paused' : s === JobStatus.Completed ? 'job.status.completed' : 'job.status.panic')

function renderStatus(r: SysJob) {
  // Completed 没有未来时刻可恢复(后端 47010),不给开关
  if (r.status === JobStatus.Completed)
    return h(NTag, { size: 'small', bordered: false }, () => statusText(r.status))
  if (!authStore.hasPerm('PUT:/api/v1/sys/job/{id}/enabled'))
    return h(NTag, { size: 'small', bordered: false, type: statusTagType[r.status] }, () => statusText(r.status))
  const sw = h(StatusSwitch, {
    value: r.status === JobStatus.Ready,
    confirm: (next: boolean) => (next ? null : t('job.pauseConfirm', { name: r.name })),
    request: (next: boolean) => jobApi.setEnabled(r.id, next),
    // 启停会重算 nextRunTime / 清连败计数,本地写回拼不出来 → 直接重拉
    'onUpdate:value': () => tableRef.value?.refresh(),
  })
  if (r.status !== JobStatus.Panic) return sw
  return h(NSpace, { size: 6, wrapItem: false, align: 'center' }, () => [
    sw,
    h(NTooltip, null, {
      trigger: () => h(NTag, { size: 'small', bordered: false, type: 'error' }, () => t('job.status.panic')),
      default: () => t('job.panicTooltip', { n: r.consecutiveErrors }),
    }),
  ])
}

const columns: ProTableColumn<SysJob>[] = [
  // 内置任务禁删,批量删除同样不可含内置(后端整批拒绝 47014)
  { type: 'selection', disabled: (r: SysJob) => r.isSystem },
  {
    key: 'name',
    title: () => t('job.name'),
    search: true,
    minWidth: 160,
    render: (r) =>
      h('div', null, [
        h('div', null, r.name),
        h('div', { style: 'font-size:12px;color:var(--color-text-tertiary);' }, r.code),
      ]),
  },
  { key: 'handlerKind', title: () => t('job.handler.kind'), width: 100, tag: true, search: true, options: handlerKindOptions },
  { key: 'trigger', title: () => t('job.trigger.kind'), minWidth: 130, ellipsis: { tooltip: true }, render: (r) => formatTriggerText(r, t) },
  { key: 'status', title: () => t('common.status'), width: 130, search: true, options: statusOptions, render: renderStatus },
  { key: 'nextRunTime', title: () => t('job.nextRunTime'), width: 160, format: 'datetime' },
  { key: 'lastRunTime', title: () => t('job.lastRunTime'), width: 160, format: 'datetime' },
  {
    key: 'numberOfRuns',
    title: () => t('job.runCount'),
    width: 110,
    align: 'center',
    render: (r) =>
      h('span', { class: 'tabular' }, [
        h('span', null, String(r.numberOfRuns)),
        h('span', { style: 'color:var(--color-text-tertiary);' }, ' / '),
        h('span', { style: r.numberOfErrors > 0 ? 'color:var(--color-danger);' : '' }, String(r.numberOfErrors)),
      ]),
  },
  {
    key: 'op',
    title: () => t('common.operation'),
    width: 240,
    fixed: 'right',
    hideInSetting: true,
    render: (r) =>
      h(NSpace, { size: 4, wrapItem: false }, () => [
        authStore.hasPerm('PUT:/api/v1/sys/job/{id}')
          ? h(NButton, { size: 'small', quaternary: true, type: 'primary', onClick: () => openEdit(r) }, () => t('common.edit'))
          : null,
        authStore.hasPerm('POST:/api/v1/sys/job/{id}/run')
          ? h(NButton, { size: 'small', quaternary: true, onClick: () => runOnce(r) }, () => t('job.runOnce'))
          : null,
        // 记录:携 jobId 跳执行记录页(那边 watch query 自动带上筛选)
        h(NButton, {
          size: 'small', quaternary: true,
          onClick: () => router.push({ path: '/system/job-log', query: { jobId: String(r.id) } }),
        }, () => t('job.viewLogs')),
        !authStore.hasPerm('DELETE:/api/v1/sys/job/{id}')
          ? null
          : r.isSystem
            ? h(NTooltip, null, {
                trigger: () => h(NButton, { size: 'small', quaternary: true, type: 'error', disabled: true }, () => t('common.delete')),
                default: () => t('job.protectedTip'),
              })
            : h(NPopconfirm, {
                onPositiveClick: () =>
                  run(() => jobApi.remove(r.id), t('job.deleted')).then((ok) => {
                    if (ok) tableRef.value?.refresh()
                  }),
              }, {
                trigger: () => h(NButton, { size: 'small', quaternary: true, type: 'error' }, () => t('common.delete')),
                default: () => t('job.deleteConfirm', { name: r.name }),
              }),
      ]),
  },
]

/** 执行一次:重操作走 dialog 确认(执行在 dialog 挂起期间跑,防连点)。 */
function runOnce(r: SysJob) {
  confirm({
    content: t('job.runConfirm', { name: r.name }),
    action: () => jobApi.run(r.id),
    successMsg: t('job.runStarted'),
  }).then((ok) => {
    if (ok) tableRef.value?.refresh()
  })
}

// ── 新增/编辑表单(四分节:基本/触发/载荷/失败处理;纯逻辑抽至 jobForm.ts) ──
const show = shallowRef(false)
const formRef = useTemplateRef<FormInst | null>('formRef')
const editingId = shallowRef<ApiId | null>(null)
const editingSystem = shallowRef(false)
const form = reactive<JobForm>(blankJobForm())

const rules: FormRules = {
  code: { required: true, whitespace: true, message: () => t('job.codeRequired'), trigger: ['input', 'blur'] },
  name: { required: true, whitespace: true, message: () => t('job.nameRequired'), trigger: ['input', 'blur'] },
  // 条件字段的 form-item 随 triggerKind/handlerKind v-if 切换,只有挂着的才参与校验
  cronExpression: { required: true, validator: () => !!form.cronExpression.trim(), message: () => t('job.trigger.cronRequired'), trigger: ['change', 'blur'] },
  intervalSeconds: { required: true, validator: () => form.intervalSeconds != null && form.intervalSeconds >= 5, message: () => t('job.trigger.intervalRequired'), trigger: ['change', 'blur'] },
  oneShotTime: { required: true, validator: () => !!form.oneShotTime, message: () => t('job.trigger.oneShotRequired'), trigger: ['change', 'blur'] },
  handlerName: { required: true, validator: () => !!form.handlerName, message: () => t('job.handler.nameRequired'), trigger: ['change', 'blur'] },
  httpUrl: { required: true, whitespace: true, message: () => t('job.handler.httpUrlRequired'), trigger: ['input', 'blur'] },
  sqlText: { required: true, whitespace: true, message: () => t('job.handler.sqlRequired'), trigger: ['input', 'blur'] },
}

// 已注册编译处理器下拉(GET /handlers);只拉一次,失败静默(下拉空了还能手看后端日志排查)
const handlerOptions = ref<{ label: string; value: string }[]>([])
// SQL 载荷总闸(后端 Jobs:Sql:Enabled)。默认按"开"起手:清单没拉到就不该凭空禁掉一种载荷,
// 真关着的话保存时后端还有 47008 兜底。
const sqlEnabled = shallowRef(true)
let handlersLoaded = false
async function ensureHandlers() {
  if (handlersLoaded) return
  try {
    const out = await jobApi.handlers()
    handlerOptions.value = out.handlers.map((n) => ({ label: n, value: n }))
    sqlEnabled.value = out.sqlEnabled
    handlersLoaded = true
  } catch {
    // 静默:处理器清单是配角,拉取失败不挡表单
  }
}

const httpMethodOptions = ['GET', 'POST', 'PUT', 'DELETE', 'PATCH', 'HEAD'].map((m) => ({ label: m, value: m }))

// ── 分节折叠 ──
const SEC = { basic: 'basic', trigger: 'trigger', handler: 'handler', advanced: 'advanced' } as const
const DEFAULT_SECTIONS = [SEC.basic, SEC.trigger, SEC.handler]
const sectionOpen = ref<string[]>([...DEFAULT_SECTIONS])

function openAdd() {
  editingId.value = null
  editingSystem.value = false
  Object.assign(form, blankJobForm())
  sectionOpen.value = [...DEFAULT_SECTIONS]
  show.value = true
  void ensureHandlers()
}

function openEdit(r: SysJob) {
  editingId.value = r.id
  editingSystem.value = r.isSystem
  Object.assign(form, jobRowToForm(r))
  sectionOpen.value = hasAdvancedJob(r) ? [...DEFAULT_SECTIONS, SEC.advanced] : [...DEFAULT_SECTIONS]
  show.value = true
  void ensureHandlers()
}

async function save() {
  await formRef.value?.validate()
  try {
    if (editingId.value === null) await jobApi.add(jobFormToInput(form))
    else await jobApi.update(editingId.value, jobFormToInput(form))
    // 文案里带「集群下最长 30 秒后生效」——各节点按 ReloadSeconds 周期重载任务表
    message.success(t('job.saved'))
    await tableRef.value?.refresh()
  } catch (e) {
    message.error(translateError(e))
    return false
  }
}
</script>

<template>
  <ProTable
    ref="tableRef"
    :columns="columns"
    :fetcher="jobApi.page"
    storage-key="sys-job"
    :checked-row-keys="checkedKeys"
    @update:checked-row-keys="(keys: (string | number)[]) => (checkedKeys = keys)"
    @error="(e) => message.error(translateError(e))"
  >
    <template #toolbar>
      <n-button v-auth="'POST:/api/v1/sys/job'" type="primary" @click="openAdd">
        <template #icon><AppIcon icon="ph:plus" :size="16" /></template>{{ t('common.add') }}
      </n-button>
      <n-button v-auth="'POST:/api/v1/sys/job/batch-delete'" type="error" :disabled="!hasSelection" @click="batchDelete">
        <template #icon><AppIcon icon="ph:trash" :size="16" /></template>{{ t('common.batchDelete') }}
      </n-button>
    </template>
  </ProTable>

  <FormContainer
    v-model:show="show"
    :title="editingId === null ? t('job.addTitle') : t('job.editTitle')"
    :width="880"
    :on-confirm="save"
    :confirm-text="t('common.save')"
  >
    <!-- 四分节都可折叠:默认展开基本/触发/载荷,高级默认收;填完可折掉减噪音。
         不拆页签——页签会藏必填项。两列栅格照 User 页:短字段并排,宽控件 span 2。 -->
    <n-form ref="formRef" :model="form" :rules="rules" label-placement="left" :label-width="112" class="job-form">
      <n-collapse v-model:expanded-names="sectionOpen" display-directive="show" class="job-sections">
        <!-- ── 基本 ── -->
        <n-collapse-item :name="SEC.basic">
          <template #header>
            <span class="job-sec-text">{{ t('job.form.sectionBasic') }}</span>
          </template>
          <n-grid cols="1 s:2" responsive="screen" :x-gap="16" :y-gap="0">
            <n-form-item-gi :label="t('job.code')" path="code">
              <n-input v-model:value="form.code" :placeholder="t('job.codePlaceholder')" :disabled="editingId !== null" />
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.name')" path="name">
              <n-input v-model:value="form.name" :placeholder="t('job.name')" />
            </n-form-item-gi>
            <n-form-item-gi :span="2" :label="t('job.remark')" :show-feedback="false">
              <n-input v-model:value="form.remark" type="textarea" :autosize="{ minRows: 1, maxRows: 2 }" />
            </n-form-item-gi>
          </n-grid>
        </n-collapse-item>

        <!-- ── 触发 ── -->
        <n-collapse-item :name="SEC.trigger">
          <template #header>
            <span class="job-sec-text">{{ t('job.form.sectionTrigger') }}</span>
          </template>
          <n-grid cols="1 s:2" responsive="screen" :x-gap="16" :y-gap="0">
            <n-form-item-gi :label="t('job.trigger.kind')" :show-feedback="false">
              <n-radio-group v-model:value="form.triggerKind">
                <n-space>
                  <n-radio :value="JobTriggerKind.Cron">{{ t('job.trigger.cron') }}</n-radio>
                  <n-radio :value="JobTriggerKind.Interval">{{ t('job.trigger.interval') }}</n-radio>
                  <n-radio :value="JobTriggerKind.OneShot">{{ t('job.trigger.oneShot') }}</n-radio>
                </n-space>
              </n-radio-group>
            </n-form-item-gi>
            <n-form-item-gi v-if="form.triggerKind === JobTriggerKind.Interval" :label="t('job.trigger.intervalSeconds')" path="intervalSeconds">
              <n-input-number v-model:value="form.intervalSeconds" :min="5" style="width: 200px">
                <template #suffix>{{ t('job.trigger.seconds') }}</template>
              </n-input-number>
            </n-form-item-gi>
            <n-form-item-gi v-if="form.triggerKind === JobTriggerKind.OneShot" :label="t('job.trigger.oneShotTime')" path="oneShotTime">
              <n-date-picker
                v-model:formatted-value="form.oneShotTime"
                type="datetime"
                value-format="yyyy-MM-dd'T'HH:mm:ss"
                clearable
                style="width: 240px"
              />
            </n-form-item-gi>
            <n-form-item-gi v-if="form.triggerKind === JobTriggerKind.Cron" :span="2" :label="t('job.trigger.cronExpression')" path="cronExpression">
              <CronEditor v-model:model-value="form.cronExpression" />
            </n-form-item-gi>
          </n-grid>
        </n-collapse-item>

        <!-- ── 载荷 ── -->
        <n-collapse-item :name="SEC.handler">
          <template #header>
            <span class="job-sec-text">{{ t('job.form.sectionHandler') }}</span>
          </template>
          <n-grid cols="1 s:2" responsive="screen" :x-gap="16" :y-gap="0">
            <n-form-item-gi :span="2" :label="t('job.handler.kind')" :show-feedback="false">
              <n-space align="center">
                <n-radio-group v-model:value="form.handlerKind" :disabled="editingSystem">
                  <n-space>
                    <n-radio :value="JobHandlerKind.Compiled">{{ t('job.handler.compiled') }}</n-radio>
                    <n-radio :value="JobHandlerKind.Http">{{ t('job.handler.http') }}</n-radio>
                    <n-radio :value="JobHandlerKind.Sql" :disabled="!sqlEnabled">{{ t('job.handler.sql') }}</n-radio>
                  </n-space>
                </n-radio-group>
                <span v-if="editingSystem" class="job-hint">{{ t('job.handler.systemPayloadLocked') }}</span>
                <span v-else-if="!sqlEnabled" class="job-hint">{{ t('job.handler.sqlDisabledHint') }}</span>
              </n-space>
            </n-form-item-gi>
            <template v-if="form.handlerKind === JobHandlerKind.Compiled">
              <n-form-item-gi :span="2" :label="t('job.handler.name')" path="handlerName">
                <n-select v-model:value="form.handlerName" filterable :disabled="editingSystem" :options="handlerOptions" :placeholder="t('job.handler.namePlaceholder')" />
              </n-form-item-gi>
              <n-form-item-gi :span="2" :label="t('job.handler.props')" :show-feedback="false">
                <div class="kv-editor">
                  <div v-for="(kv, i) in form.props" :key="kv.id" class="kv-row">
                    <n-input v-model:value="kv.key" size="small" :disabled="editingSystem" :placeholder="t('job.handler.propKey')" />
                    <n-input v-model:value="kv.value" size="small" :disabled="editingSystem" :placeholder="t('job.handler.propValue')" />
                    <n-button v-if="!editingSystem" quaternary circle size="small" @click="form.props.splice(i, 1)">
                      <template #icon><AppIcon icon="ph:x" :size="14" /></template>
                    </n-button>
                  </div>
                  <n-button v-if="!editingSystem" dashed size="small" @click="form.props.push(createKvItem())">
                    <template #icon><AppIcon icon="ph:plus" :size="14" /></template>{{ t('job.handler.addProp') }}
                  </n-button>
                </div>
              </n-form-item-gi>
            </template>
            <template v-if="form.handlerKind === JobHandlerKind.Http">
              <n-form-item-gi :span="2" :label="t('job.handler.httpUrl')" path="httpUrl">
                <n-input v-model:value="form.httpUrl" :disabled="editingSystem" placeholder="https://example.com/api/task" />
              </n-form-item-gi>
              <n-form-item-gi :label="t('job.handler.httpMethod')" :show-feedback="false">
                <n-select v-model:value="form.httpMethod" :disabled="editingSystem" :options="httpMethodOptions" style="width: 160px" />
              </n-form-item-gi>
              <n-form-item-gi :label="t('job.handler.successStatuses')" :show-feedback="false">
                <n-input v-model:value="form.successStatuses" :disabled="editingSystem" :placeholder="t('job.handler.successStatusesPlaceholder')" style="width: 240px" />
              </n-form-item-gi>
              <n-form-item-gi :span="2" :label="t('job.handler.httpHeaders')" :show-feedback="false">
                <div class="kv-editor">
                  <div v-for="(kv, i) in form.headers" :key="kv.id" class="kv-row">
                    <n-input v-model:value="kv.key" size="small" :disabled="editingSystem" :placeholder="t('job.handler.propKey')" />
                    <n-input v-model:value="kv.value" size="small" :disabled="editingSystem" :placeholder="t('job.handler.propValue')" />
                    <n-button v-if="!editingSystem" quaternary circle size="small" @click="form.headers.splice(i, 1)">
                      <template #icon><AppIcon icon="ph:x" :size="14" /></template>
                    </n-button>
                  </div>
                  <n-button v-if="!editingSystem" dashed size="small" @click="form.headers.push(createKvItem())">
                    <template #icon><AppIcon icon="ph:plus" :size="14" /></template>{{ t('job.handler.addProp') }}
                  </n-button>
                  <span v-if="editingId !== null" class="kv-hint">{{ t('job.handler.headersMaskHint') }}</span>
                </div>
              </n-form-item-gi>
              <n-form-item-gi :span="2" :label="t('job.handler.httpBody')" :show-feedback="false">
                <n-input v-model:value="form.httpBody" :disabled="editingSystem" type="textarea" :autosize="{ minRows: 2, maxRows: 5 }" />
              </n-form-item-gi>
            </template>
            <n-form-item-gi v-if="form.handlerKind === JobHandlerKind.Sql" :span="2" :label="t('job.handler.sqlText')" path="sqlText">
              <n-input v-model:value="form.sqlText" :disabled="editingSystem" type="textarea" :autosize="{ minRows: 3, maxRows: 8 }" placeholder="UPDATE ..." />
            </n-form-item-gi>
          </n-grid>
        </n-collapse-item>

        <!-- ── 高级(默认收;十项都有缺省且无校验,折不折都能存) ── -->
        <!-- 比上面三节更松:单选整行不挤半列;数字+说明用 inline 横排,y-gap 给行距 -->
        <n-collapse-item :name="SEC.advanced" class="job-advanced">
          <template #header>
            <span class="job-sec-text">{{ t('job.form.sectionAdvanced') }}</span>
            <span class="job-hint">{{ t('job.form.sectionAdvancedHint') }}</span>
          </template>
          <n-grid cols="1 s:2" responsive="screen" :x-gap="24" :y-gap="4">
            <n-form-item-gi :label="t('job.form.startTime')" :show-feedback="false">
              <n-date-picker
                v-model:formatted-value="form.startTime"
                type="datetime"
                value-format="yyyy-MM-dd'T'HH:mm:ss"
                clearable
                :placeholder="t('job.form.windowPlaceholder')"
                style="width: 100%"
              />
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.endTime')" :show-feedback="false">
              <n-date-picker
                v-model:formatted-value="form.endTime"
                type="datetime"
                value-format="yyyy-MM-dd'T'HH:mm:ss"
                clearable
                :placeholder="t('job.form.windowPlaceholder')"
                style="width: 100%"
              />
            </n-form-item-gi>
            <!-- 文案较长的单选独占整行,半列会折成两行很难看 -->
            <n-form-item-gi :span="2" :label="t('job.form.misfireStrategy')" :show-feedback="false">
              <n-radio-group v-model:value="form.misfireStrategy">
                <n-space :size="16">
                  <n-radio :value="JobMisfireStrategy.Skip">{{ t('job.form.misfireSkip') }}</n-radio>
                  <n-radio :value="JobMisfireStrategy.FireOnceNow">{{ t('job.form.misfireFireOnceNow') }}</n-radio>
                </n-space>
              </n-radio-group>
            </n-form-item-gi>
            <n-form-item-gi :span="2" :label="t('job.form.concurrencyMode')" :show-feedback="false">
              <n-radio-group v-model:value="form.concurrencyMode">
                <n-space :size="16">
                  <n-radio :value="JobConcurrencyMode.SerialSkip">{{ t('job.form.concurrencySerial') }}</n-radio>
                  <n-radio :value="JobConcurrencyMode.Parallel">{{ t('job.form.concurrencyParallel') }}</n-radio>
                </n-space>
              </n-radio-group>
            </n-form-item-gi>
            <n-form-item-gi :span="2" :label="t('job.form.logMode')" :show-feedback="false">
              <n-radio-group v-model:value="form.logMode">
                <n-space :size="16">
                  <n-radio :value="JobLogMode.Always">{{ t('job.form.logModeAlways') }}</n-radio>
                  <n-radio :value="JobLogMode.SkipWhenIdle">{{ t('job.form.logModeSkipIdle') }}</n-radio>
                  <n-radio :value="JobLogMode.FailureOnly">{{ t('job.form.logModeFailureOnly') }}</n-radio>
                </n-space>
              </n-radio-group>
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.timeoutSeconds')" :show-feedback="false">
              <div class="job-inline">
                <n-input-number v-model:value="form.timeoutSeconds" :min="0" style="width: 140px" />
                <span class="job-hint">{{ t('job.form.timeoutHint') }}</span>
              </div>
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.retryCount')" :show-feedback="false">
              <n-input-number v-model:value="form.retryCount" :min="0" :max="10" style="width: 140px" />
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.retryIntervalSeconds')" :show-feedback="false">
              <n-input-number v-model:value="form.retryIntervalSeconds" :min="0" style="width: 140px" />
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.failAlertThreshold')" :show-feedback="false">
              <div class="job-inline">
                <n-input-number v-model:value="form.failAlertThreshold" :min="0" style="width: 140px" />
                <span class="job-hint">{{ t('job.form.failAlertHint') }}</span>
              </div>
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.alertByNotice')" :show-feedback="false">
              <n-switch v-model:value="form.alertByNotice" />
            </n-form-item-gi>
            <n-form-item-gi :label="t('job.form.alertEmails')" :show-feedback="false">
              <n-input v-model:value="form.alertEmails" :placeholder="t('job.form.alertEmailsPlaceholder')" />
            </n-form-item-gi>
          </n-grid>
        </n-collapse-item>
      </n-collapse>
    </n-form>
  </FormContainer>
</template>

<style scoped>
.kv-editor {
  display: flex;
  flex-direction: column;
  gap: 8px;
  width: 100%;
}
.kv-row {
  display: flex;
  gap: 8px;
  align-items: center;
}
.kv-hint {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}
.job-hint {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
  white-space: nowrap;
  line-height: 1.4;
}
/* 数字框 + 旁注同一行,不跟 label 抢半列宽度 */
.job-inline {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: nowrap;
  min-width: 0;
}
.job-sec-text {
  font-size: var(--font-size-sm);
  font-weight: 600;
}
/* 分节折叠:头像分节标题;内容区留呼吸感 */
.job-sections :deep(.n-collapse-item) {
  margin: 0;
}
.job-sections :deep(.n-collapse-item__header) {
  padding: 10px 0;
}
.job-sections :deep(.n-collapse-item__content-inner) {
  padding: 4px 0 12px;
}
.job-sections :deep(.n-form-item) {
  margin-bottom: 14px;
}
.job-sections :deep(.n-form-item-feedback-wrapper:empty),
.job-sections :deep(.n-form-item-feedback-wrapper:has(:empty)) {
  min-height: 0;
}
/* 高级区再松一点:行距 + label 别贴控件 */
.job-advanced :deep(.n-form-item) {
  margin-bottom: 18px;
}
.job-advanced :deep(.n-form-item-label) {
  padding-right: 12px;
}
</style>

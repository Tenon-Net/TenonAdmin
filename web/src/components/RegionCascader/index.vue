<script setup lang="ts">
// 离线省市区行政区划级联选择器：按需动态导入 @vant/area-data 独立分包，支持级数裁剪、
// 名称与 6 位行政区划编码搜索、任意级选择及外部传入自定义选项树，适用于气隙内网环境。
import { computed, onBeforeUnmount, shallowRef, watch } from 'vue'
import { NButton, NCascader, NSpin, NText, useMessage, type CascaderOption } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import {
  filterRegionPath,
  findRegionPathByCode,
  loadRegionTree,
  resolveRegionOptionsByCodes,
  type RegionLevel,
  type RegionOption,
} from '@/utils/region'

const props = withDefaults(
  defineProps<{
    /** 选中的区划编码路径，例如 ['110000', '110100', '110105'] */
    modelValue?: string[] | null
    /** 级联层级：1=省，2=省/市，3=省/市/区县 */
    level?: RegionLevel
    /** 是否允许选择任意一级（默认仅允许选中末级节点） */
    changeOnSelect?: boolean
    /** 是否显示清除按钮 */
    clearable?: boolean
    /** 是否可搜索（支持中文名称与 6 位区划编码） */
    filterable?: boolean
    /** 是否禁用 */
    disabled?: boolean
    /** 自定义占位文案（未传时按 level 自动选用对应语言包文案） */
    placeholder?: string
    /** 选中路径展示分隔符 */
    separator?: string
    /** 子级展开触发方式 */
    expandTrigger?: 'click' | 'hover'
    /** 自定义级联选项树（传入后直接使用，跳过默认行政区划数据按需加载） */
    options?: RegionOption[]
  }>(),
  {
    modelValue: null,
    level: 3,
    changeOnSelect: false,
    clearable: true,
    filterable: true,
    disabled: false,
    separator: ' / ',
    expandTrigger: 'click',
  },
)

const emit = defineEmits<{
  (e: 'update:modelValue', value: string[] | null): void
  (e: 'change', value: string[] | null, options: RegionOption[]): void
  (e: 'error', error: unknown): void
}>()

const { t } = useI18n()

function useOptionalMessage() {
  try {
    return useMessage()
  } catch {
    return null
  }
}

const message = useOptionalMessage()
const loadedOptions = shallowRef<RegionOption[]>([])
const loading = shallowRef(false)
const loadError = shallowRef(false)

let disposed = false
let requestSeq = 0

onBeforeUnmount(() => {
  disposed = true
})

async function ensureRegionOptions() {
  const seq = ++requestSeq
  if (props.options !== undefined) {
    loading.value = false
    loadError.value = false
    return
  }

  loading.value = true
  loadError.value = false
  try {
    const tree = await loadRegionTree(props.level)
    if (disposed || seq !== requestSeq) return
    loadedOptions.value = tree
  } catch (error) {
    if (disposed || seq !== requestSeq) return
    loadError.value = true
    emit('error', error)
    message?.error(t('region.loadFailed'))
  } finally {
    if (!disposed && seq === requestSeq) {
      loading.value = false
    }
  }
}

watch(
  () => [props.level, props.options] as const,
  () => {
    void ensureRegionOptions()
  },
  { immediate: true },
)

const resolvedOptions = computed<CascaderOption[]>(() => {
  const source = props.options ?? loadedOptions.value
  return source as unknown as CascaderOption[]
})

// Naive UI 单选级联组件接收末级节点编码，而组件对外统一以编码路径数组表示完整区划层级
const selectedCode = computed<string | null>(() => {
  if (!props.modelValue?.length) return null
  return props.modelValue[props.modelValue.length - 1] ?? null
})

const resolvedPlaceholder = computed(() => {
  if (props.placeholder) return props.placeholder
  if (props.level === 1) return t('region.placeholderProvince')
  if (props.level === 2) return t('region.placeholderCity')
  return t('region.placeholder')
})

function handleFilter(
  pattern: string,
  _option: CascaderOption,
  path: CascaderOption[],
): boolean {
  return filterRegionPath(
    pattern,
    path.map((item) => ({
      value: String(item.value ?? ''),
      label: String(item.label ?? ''),
    })),
  )
}

function handleUpdateValue(
  value: string | string[] | null,
  _option?: CascaderOption | null,
  pathValues?: CascaderOption[] | null,
) {
  if (value === null || value === undefined || (Array.isArray(value) && value.length === 0)) {
    emit('update:modelValue', null)
    emit('change', null, [])
    return
  }

  let nextOptions: RegionOption[]
  let nextCodes: string[]

  if (Array.isArray(pathValues) && pathValues.length > 0) {
    nextOptions = pathValues.map((item) => item as unknown as RegionOption)
    nextCodes = nextOptions.map((item) => item.value)
  } else if (Array.isArray(value)) {
    nextCodes = value.map((item) => String(item))
    nextOptions = resolveRegionOptionsByCodes(
      (props.options ?? loadedOptions.value),
      nextCodes,
    )
  } else {
    const targetCode = String(value)
    nextOptions = findRegionPathByCode(props.options ?? loadedOptions.value, targetCode)
    nextCodes = nextOptions.length > 0 ? nextOptions.map((item) => item.value) : [targetCode]
  }

  emit('update:modelValue', nextCodes)
  emit('change', nextCodes, nextOptions)
}
</script>

<template>
  <NCascader
    :value="selectedCode"
    :options="resolvedOptions"
    :placeholder="resolvedPlaceholder"
    :clearable="clearable"
    :filterable="filterable"
    :disabled="disabled"
    :separator="separator"
    :expand-trigger="expandTrigger"
    :check-strategy="changeOnSelect ? 'all' : 'child'"
    :filter="handleFilter"
    @update:value="handleUpdateValue"
  >
    <template v-if="loading" #arrow>
      <NSpin :size="14" />
    </template>
    <template v-if="loading || loadError" #empty>
      <div class="region-empty-state">
        <NSpin v-if="loading" size="small" />
        <template v-else>
          <NText depth="3">{{ t('region.loadFailed') }}</NText>
          <NButton text type="primary" size="small" @click="ensureRegionOptions">
            {{ t('common.retry') }}
          </NButton>
        </template>
      </div>
    </template>
  </NCascader>
</template>

<style scoped>
.region-empty-state {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
}
</style>

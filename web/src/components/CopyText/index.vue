<script setup lang="ts">
// 行内可复制文本:表格单元格、详情值等轻量复用。Clipboard API 不可用时自动降级 execCommand('copy')，
// 点击通过 @click.stop 阻断行选中冒泡，卸载时清理复制反馈定时器。
import { computed, onBeforeUnmount, shallowRef } from 'vue'
import { NButton, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'

const props = withDefaults(
  defineProps<{
    /** 展示文本 */
    value?: string | number | null
    /** 实际复制文本（未传时取 value） */
    copyValue?: string | number | null
    /** 空值占位符 */
    placeholder?: string
    /** 超长单行省略 */
    truncate?: boolean
    /** 等宽字体展示 */
    monospace?: boolean
    /** 复制成功是否额外弹轻提示 */
    showMessage?: boolean
    /** 鼠标悬停提示（未传时在可复制状态随 copied 切换） */
    tooltip?: string
  }>(),
  {
    placeholder: '—',
    truncate: false,
    monospace: false,
    showMessage: false,
  },
)

const emit = defineEmits<{
  (e: 'copied', text: string): void
  (e: 'error'): void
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

const copied = shallowRef(false)
let resetTimer: ReturnType<typeof setTimeout> | null = null

const displayText = computed(() => {
  if (props.value == null) return ''
  return String(props.value)
})

const textToCopy = computed(() => {
  const source = props.copyValue !== undefined ? props.copyValue : props.value
  if (source == null) return ''
  return String(source)
})

const hasDisplay = computed(() => displayText.value.length > 0)
const canCopy = computed(() => textToCopy.value.length > 0)

function clearResetTimer() {
  if (resetTimer !== null) {
    clearTimeout(resetTimer)
    resetTimer = null
  }
}

async function copyFallback(text: string): Promise<boolean> {
  if (typeof document === 'undefined') return false
  const ta = document.createElement('textarea')
  ta.value = text
  ta.setAttribute('readonly', '')
  ta.style.position = 'fixed'
  ta.style.opacity = '0'
  document.body.appendChild(ta)
  ta.select()
  try {
    return document.execCommand('copy')
  } catch {
    return false
  } finally {
    document.body.removeChild(ta)
  }
}

async function handleCopy() {
  const target = textToCopy.value
  if (!target) return
  let ok = false
  try {
    if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(target)
      ok = true
    }
  } catch {
    ok = false
  }
  if (!ok) ok = await copyFallback(target)

  if (!ok) {
    message?.error(t('common.copyFailed'))
    emit('error')
    return
  }

  copied.value = true
  clearResetTimer()
  resetTimer = setTimeout(() => {
    copied.value = false
    resetTimer = null
  }, 1500)
  if (props.showMessage) message?.success(t('common.copied'))
  emit('copied', target)
}

onBeforeUnmount(() => {
  clearResetTimer()
})
</script>

<template>
  <span v-if="!hasDisplay && !canCopy" class="copy-text-empty">{{ props.placeholder }}</span>
  <span v-else class="copy-text">
    <span
      class="copy-text-value"
      :class="{ 'is-truncate': props.truncate, 'is-mono': props.monospace }"
      :title="props.truncate ? displayText : undefined"
    >
      {{ hasDisplay ? displayText : props.placeholder }}
    </span>
    <n-button
      v-if="canCopy"
      class="copy-text-btn"
      size="tiny"
      quaternary
      :aria-label="copied ? t('common.copied') : (props.tooltip || t('common.copy'))"
      :title="copied ? t('common.copied') : (props.tooltip || t('common.copy'))"
      @click.stop="handleCopy"
    >
      <template #icon>
        <AppIcon :icon="copied ? 'ph:check' : 'ph:copy'" :size="14" />
      </template>
    </n-button>
  </span>
</template>

<style scoped>
.copy-text {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  max-width: 100%;
  vertical-align: middle;
}

.copy-text-value {
  min-width: 0;
}

.copy-text-value.is-truncate {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.copy-text-value.is-mono {
  font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
}

.copy-text-btn {
  flex-shrink: 0;
}
</style>

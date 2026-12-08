<script setup lang="ts">
// 敏感文本展示与受控揭敏:
// 1. 默认仅展示脱敏串,严禁在未揭敏态暴露复制按钮;
// 2. 支持受审计异步揭敏(reveal)与本地类别脱敏切换(maskKind)两种模式;
// 3. 表格行复用、props 变化或到达 autoHideMs 时自动收起明文并作废在途异步结果。
import { computed, onBeforeUnmount, shallowRef, watch } from 'vue'
import { NButton, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import CopyText from '@/components/CopyText/index.vue'
import { maskText, type SensitiveMaskKind } from '@/utils/maskText'
import { translateError } from '@/utils/error'

const props = withDefaults(
  defineProps<{
    /** 展示值：传 reveal 时通常为后端已脱敏文本；仅传 maskKind 时可传明文由前端本地脱敏 */
    value?: string | null
    /** 本地脱敏类别（未传 reveal 时生效） */
    maskKind?: SensitiveMaskKind
    /** 是否允许显示切换明文按钮（由权限码门控传入） */
    canReveal?: boolean
    /** 异步受审计揭敏回调；提供时优先于本地 maskKind */
    reveal?: () => Promise<string | null | undefined>
    /** 揭敏后是否允许一键复制明文 */
    copyable?: boolean
    /** 明文自动隐藏毫秒数（<= 0 关闭自动隐藏） */
    autoHideMs?: number
    /** 空值占位符 */
    placeholder?: string
    /** 等宽字体展示 */
    monospace?: boolean
  }>(),
  {
    canReveal: true,
    copyable: true,
    autoHideMs: 30000,
    placeholder: '—',
    monospace: true,
  },
)

const { t } = useI18n()

function useOptionalMessage() {
  try {
    return useMessage()
  } catch {
    return null
  }
}
const message = useOptionalMessage()

const revealed = shallowRef(false)
const loading = shallowRef(false)
const plainText = shallowRef('')

let requestToken = 0
let disposed = false
let hideTimer: ReturnType<typeof setTimeout> | null = null

const hasValue = computed(() => props.value != null && props.value.length > 0)
const canToggle = computed(() => hasValue.value && props.canReveal && Boolean(props.reveal || props.maskKind))

const maskedDisplay = computed(() => {
  if (!hasValue.value) return ''
  if (props.maskKind && !props.reveal) return maskText(props.value, props.maskKind)
  return props.value ?? ''
})

function clearHideTimer() {
  if (hideTimer !== null) {
    clearTimeout(hideTimer)
    hideTimer = null
  }
}

function hide() {
  requestToken += 1
  clearHideTimer()
  revealed.value = false
  loading.value = false
  plainText.value = ''
}

function scheduleAutoHide() {
  clearHideTimer()
  if (props.autoHideMs > 0) {
    hideTimer = setTimeout(() => {
      if (!disposed) hide()
    }, props.autoHideMs)
  }
}

async function toggle() {
  if (loading.value || !canToggle.value) return
  if (revealed.value) {
    hide()
    return
  }

  if (!props.reveal) {
    plainText.value = props.value ?? ''
    revealed.value = true
    scheduleAutoHide()
    return
  }

  const token = ++requestToken
  loading.value = true
  try {
    const result = await props.reveal()
    if (disposed || token !== requestToken) return
    plainText.value = result ?? props.value ?? ''
    revealed.value = true
    scheduleAutoHide()
  } catch (e) {
    if (disposed || token !== requestToken) return
    message?.error(translateError(e))
  } finally {
    if (!disposed && token === requestToken)
      loading.value = false
  }
}

watch(
  () => [props.value, props.maskKind, props.reveal, props.canReveal],
  () => {
    hide()
  },
)

onBeforeUnmount(() => {
  disposed = true
  requestToken += 1
  clearHideTimer()
})
</script>

<template>
  <span v-if="!hasValue" class="sensitive-text-empty">{{ props.placeholder }}</span>
  <span v-else class="sensitive-text">
    <CopyText
      v-if="revealed && props.copyable && plainText"
      :value="plainText"
      :monospace="props.monospace"
    />
    <span v-else class="sensitive-text-value" :class="{ 'is-mono': props.monospace }">
      {{ revealed ? plainText : maskedDisplay }}
    </span>
    <n-button
      v-if="canToggle"
      class="sensitive-text-btn"
      size="tiny"
      quaternary
      :loading="loading"
      :aria-label="revealed ? t('common.hide') : t('common.reveal')"
      :title="revealed ? t('common.hide') : t('common.reveal')"
      @click.stop="toggle"
    >
      <template #icon>
        <AppIcon :icon="revealed ? 'ph:eye-slash' : 'ph:eye'" :size="14" />
      </template>
    </n-button>
  </span>
</template>

<style scoped>
.sensitive-text {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  max-width: 100%;
  vertical-align: middle;
}

.sensitive-text-value.is-mono {
  font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
}

.sensitive-text-btn {
  flex-shrink: 0;
}
</style>

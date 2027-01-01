<script setup lang="ts">
/**
 * 移动端免登分享审批页（Issue #101）。
 * 路由：/m/approve/:token?（公开独立整屏页，不依赖后台会话与壳布局）。
 * 安全：提取凭证后立即经 history.replaceState 清理地址栏；解锁票据仅存 sessionStorage。
 */
import { computed, nextTick, onMounted, ref, shallowRef } from 'vue'
import { useRoute } from 'vue-router'
import {
  NAlert,
  NButton,
  NInput,
  NModal,
  NResult,
  NSelect,
  NSpin,
  NTag,
  useMessage,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import FontSizeControl from '@/components/FontSizeControl.vue'
import { ApiError } from '@/api'
import { wfMobilePublicApi } from '@/api/workflow'
import {
  extractMobileShareTokenFromHash,
  persistMobileShareToken,
  readStoredMobileShareToken,
} from '@/utils/mobileShareToken'
import { formatWorkflowDateTime, taskActionKey } from '@/workflow/statusLabels'
import { translateError } from '@/utils/error'
import type { WfMobileAttachment, WfMobileEnvelope } from '@/types/workflow'

const API_BASE = (import.meta.env.VITE_API_BASE ?? '').replace(/\/+$/, '')

type MobileAction = 'approve' | 'return' | 'reject'

const route = useRoute()
const message = useMessage()
const { t, tm, rt } = useI18n()

const loading = shallowRef(true)
const unlocking = shallowRef(false)
const submitting = shallowRef(false)
const token = shallowRef('')
const unlockTicket = shallowRef<string | null>(null)
const envelope = ref<WfMobileEnvelope | null>(null)
const pageError = shallowRef<string | null>(null)

const digits = ref<string[]>(['', '', '', ''])
const digitInputs = ref<Array<HTMLInputElement | null>>([null, null, null, null])
const codeError = shallowRef<string | null>(null)
const attemptsLeft = shallowRef<number | null>(null)

const actionSheetOpen = shallowRef(false)
const activeAction = shallowRef<MobileAction>('approve')
const comment = shallowRef('')
const targetNodeId = shallowRef<string | null>(null)
const requestId = shallowRef('')

const previewItem = ref<WfMobileAttachment | null>(null)

function ticketStorageKey(rawToken: string): string {
  return `tenon_wf_mobile_ticket:${rawToken.slice(0, 12)}`
}

function readTokenFromUrl(): string {
  const hash = route.hash || (typeof window !== 'undefined' ? window.location.hash : '')
  const fromHash = extractMobileShareTokenFromHash(hash)
  if (fromHash) return fromHash
  const paramToken = typeof route.params.token === 'string' ? route.params.token.trim() : ''
  if (paramToken) return paramToken
  const queryToken = typeof route.query.t === 'string' ? route.query.t.trim() : ''
  if (queryToken) return queryToken
  return ''
}

function resolveInitialToken(): string {
  const fromUrl = readTokenFromUrl()
  if (fromUrl) {
    persistMobileShareToken(fromUrl)
    return fromUrl
  }
  return readStoredMobileShareToken()
}

function readStoredTicket(rawToken: string): string | null {
  try {
    return sessionStorage.getItem(ticketStorageKey(rawToken))
  } catch {
    return null
  }
}

function saveStoredTicket(rawToken: string, value: string | null) {
  unlockTicket.value = value
  try {
    if (value) sessionStorage.setItem(ticketStorageKey(rawToken), value)
    else sessionStorage.removeItem(ticketStorageKey(rawToken))
  } catch {
    // 忽略受限浏览器存储异常。
  }
}

function resolveAssetUrl(url: string | null | undefined): string {
  if (!url) return ''
  if (/^https?:\/\//i.test(url)) return url
  return `${API_BASE}${url.startsWith('/') ? '' : '/'}${url}`
}

function formatFileSize(bytes: number | string | undefined): string {
  const value = Number(bytes ?? 0)
  if (!Number.isFinite(value) || value <= 0) return '—'
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / (1024 * 1024)).toFixed(1)} MB`
}

function formatWaiting(iso: string | undefined): string {
  if (!iso) return ''
  const ts = Date.parse(iso)
  if (!Number.isFinite(ts)) return ''
  const mins = Math.max(0, Math.floor((Date.now() - ts) / 60_000))
  if (mins < 1) return t('workflow.mobile.waitingNow')
  if (mins < 60) return t('workflow.mobile.waiting', { duration: t('workflow.mobile.minutes', { n: mins }) })
  if (mins < 1440) return t('workflow.mobile.waiting', { duration: t('workflow.mobile.hours', { n: Math.floor(mins / 60) }) })
  return t('workflow.mobile.waiting', { duration: t('workflow.mobile.days', { n: Math.floor(mins / 1440) }) })
}

function readQuickPhrases(key: 'quickApprove' | 'quickReturn'): string[] {
  const raw = tm(`workflow.mobile.${key}`)
  if (!Array.isArray(raw)) return []
  return raw.map((item) => (typeof item === 'string' ? item : rt(item)))
}

function createRequestId(): string {
  const rand = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID().replace(/-/g, '')
    : `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 10)}`
  return `mob-${rand}`.slice(0, 64)
}

const pending = computed(() => envelope.value?.pending ?? null)
const receipt = computed(() => envelope.value?.receipt ?? null)
const joinedCode = computed(() => digits.value.join(''))
const canUnlock = computed(() => /^\d{4}$/.test(joinedCode.value) && !unlocking.value)
const needComment = computed(() => activeAction.value === 'reject' || activeAction.value === 'return')
const returnTargetOptions = computed(() =>
  (pending.value?.returnTargets ?? []).map((item) => ({
    label: item.nodeName || item.nodeId || '',
    value: item.nodeId || '',
  })),
)
const quickPhrases = computed(() =>
  activeAction.value === 'approve' ? readQuickPhrases('quickApprove') : readQuickPhrases('quickReturn'),
)

const terminalState = computed(() => {
  if (!token.value) return 'noToken'
  const state = envelope.value?.state
  if (state && ['disabled', 'invalid', 'expired', 'revoked', 'lockedOut'].includes(state)) return state
  return null
})

const receiptTitle = computed(() => {
  switch (receipt.value?.outcome) {
    case 'actedByMe': return t('workflow.mobile.receiptActedByMe')
    case 'returned': return t('workflow.mobile.receiptReturned')
    case 'instanceClosed': return t('workflow.mobile.receiptClosed')
    default: return t('workflow.mobile.receiptHandledByOther')
  }
})

function actionLabel(kind: MobileAction): string {
  const labels = pending.value?.buttonLabels
  const custom = kind === 'approve'
    ? labels?.approve
    : kind === 'reject'
      ? labels?.reject
      : labels?.return
  return custom?.trim() || t(`workflow.mobile.${kind}`)
}

const confirmButtonLabel = computed(() => {
  if (activeAction.value === 'approve') return t('workflow.mobile.confirmApprove')
  if (activeAction.value === 'reject') return t('workflow.mobile.confirmReject')
  return t('workflow.mobile.confirmReturn')
})

async function loadEnvelope() {
  if (!token.value) {
    loading.value = false
    return
  }
  loading.value = true
  pageError.value = null
  try {
    const data = await wfMobilePublicApi.envelope(token.value, unlockTicket.value)
    envelope.value = data
    attemptsLeft.value = data.attemptsLeft == null ? null : Number(data.attemptsLeft)
    if (data.state === 'locked') {
      saveStoredTicket(token.value, null)
      await nextTick()
      digitInputs.value[0]?.focus()
    }
  } catch (e) {
    pageError.value = translateError(e)
  } finally {
    loading.value = false
  }
}

function setDigitRef(index: number, el: unknown) {
  digitInputs.value[index] = el instanceof HTMLInputElement ? el : null
}

function clearDigits() {
  digits.value = ['', '', '', '']
  void nextTick(() => digitInputs.value[0]?.focus())
}

function applyPastedCode(text: string) {
  const matched = text.match(/\d{4}/)?.[0] ?? text.replace(/\D/g, '').slice(0, 4)
  if (!matched) return
  const next = ['', '', '', '']
  for (let i = 0; i < Math.min(4, matched.length); i += 1) {
    next[i] = matched[i] ?? ''
  }
  digits.value = next
  codeError.value = null
  if (matched.length === 4) {
    void submitUnlock(matched)
  } else {
    void nextTick(() => digitInputs.value[matched.length]?.focus())
  }
}

function onDigitInput(index: number, event: Event) {
  const target = event.target as HTMLInputElement
  const raw = target.value.replace(/\D/g, '')
  if (raw.length > 1) {
    applyPastedCode(raw)
    return
  }
  const next = [...digits.value]
  next[index] = raw
  digits.value = next
  codeError.value = null
  if (raw && index < 3) {
    digitInputs.value[index + 1]?.focus()
  }
  if (next.join('').length === 4) {
    void submitUnlock(next.join(''))
  }
}

function onDigitKeydown(index: number, event: KeyboardEvent) {
  if (event.key === 'Backspace' && !digits.value[index] && index > 0) {
    const next = [...digits.value]
    next[index - 1] = ''
    digits.value = next
    digitInputs.value[index - 1]?.focus()
  } else if (event.key === 'Enter' && canUnlock.value) {
    void submitUnlock(joinedCode.value)
  }
}

function onDigitPaste(event: ClipboardEvent) {
  const text = event.clipboardData?.getData('text') ?? ''
  if (!text) return
  event.preventDefault()
  applyPastedCode(text)
}

async function submitUnlock(code?: string) {
  const finalCode = (code ?? joinedCode.value).trim()
  if (!token.value || !/^\d{4}$/.test(finalCode) || unlocking.value) return
  unlocking.value = true
  codeError.value = null
  try {
    const result = await wfMobilePublicApi.unlock(token.value, finalCode)
    saveStoredTicket(token.value, result.unlockTicket)
    envelope.value = result.envelope
    digits.value = ['', '', '', '']
  } catch (e) {
    const text = translateError(e)
    codeError.value = text
    if (e instanceof ApiError) {
      if (e.code === 48060) {
        envelope.value = envelope.value
          ? { ...envelope.value, state: 'lockedOut' }
          : { state: 'lockedOut' }
        saveStoredTicket(token.value, null)
        return
      }
      if (e.code === 48061 && e.args?.attemptsLeft != null) {
        attemptsLeft.value = Number(e.args.attemptsLeft)
      }
      if (e.code === 48059) {
        await loadEnvelope()
        return
      }
    }
    clearDigits()
  } finally {
    unlocking.value = false
  }
}

function openDecision(kind: MobileAction) {
  activeAction.value = kind
  comment.value = ''
  targetNodeId.value = pending.value?.returnTargets?.[0]?.nodeId ?? null
  requestId.value = createRequestId()
  actionSheetOpen.value = true
}

function pickQuickPhrase(phrase: string) {
  comment.value = phrase
}

async function submitDecision() {
  if (!token.value || !unlockTicket.value || submitting.value) return
  if (needComment.value && !comment.value.trim()) {
    message.warning(t('workflow.mobile.commentRequiredPlaceholder'))
    return
  }
  submitting.value = true
  try {
    const updated = await wfMobilePublicApi.decide(token.value, unlockTicket.value, {
      action: activeAction.value,
      comment: comment.value.trim() || null,
      targetNodeId: activeAction.value === 'return' && pending.value?.returnPolicy === 'any'
        ? targetNodeId.value
        : null,
      requestId: requestId.value,
    })
    envelope.value = updated
    actionSheetOpen.value = false
    message.success(t('common.success'))
  } catch (e) {
    const text = translateError(e)
    message.error(text)
    if (e instanceof ApiError && e.code === 48062) {
      saveStoredTicket(token.value, null)
      actionSheetOpen.value = false
      await loadEnvelope()
    } else if (e instanceof ApiError && (e.code === 48059 || e.code === 48060)) {
      saveStoredTicket(token.value, null)
      actionSheetOpen.value = false
      await loadEnvelope()
    }
  } finally {
    submitting.value = false
  }
}

onMounted(() => {
  token.value = resolveInitialToken()
  if (token.value) unlockTicket.value = readStoredTicket(token.value)
  void loadEnvelope()
})
</script>

<template>
  <main class="wf-mob-page">
    <div class="wf-mob-shell">
      <details class="wf-mob-font">
        <summary>
          <span class="wf-mob-brand">{{ t('workflow.mobile.title') }}</span>
          <span>{{ t('settings.fontSize') }}</span>
        </summary>
        <FontSizeControl />
      </details>

      <n-spin :show="loading">
        <div v-if="pageError" class="wf-mob-card">
          <n-result status="error" :title="pageError">
            <template #footer>
              <n-button type="primary" @click="loadEnvelope">{{ t('workflow.detail.retry') }}</n-button>
            </template>
          </n-result>
        </div>

        <div v-else-if="terminalState" class="wf-mob-card">
          <n-result
            :status="terminalState === 'lockedOut' ? 'error' : 'warning'"
            :title="t(`workflow.mobile.${terminalState}`)"
          />
        </div>

        <section v-else-if="envelope?.state === 'locked'" class="wf-mob-card wf-mob-lock">
          <div class="wf-mob-lock-badge">{{ envelope.nodeName || t('workflow.node.approval') }}</div>
          <h1 class="wf-mob-heading">{{ t('workflow.mobile.enterCodeTitle') }}</h1>
          <p class="wf-mob-hint">
            {{
              t('workflow.mobile.envelopeHint', {
                name: envelope.definitionName || t('workflow.mobile.title'),
                assignee: envelope.maskedAssigneeName || '*',
              })
            }}
          </p>

          <div class="wf-mob-code-row" @paste="onDigitPaste">
            <input
              v-for="index in 4"
              :key="index"
              :ref="(el) => setDigitRef(index - 1, el)"
              :value="digits[index - 1]"
              :aria-label="`${t('workflow.mobile.enterCodeTitle')} ${index}`"
              :disabled="unlocking"
              class="wf-mob-code-box"
              type="text"
              inputmode="numeric"
              autocomplete="one-time-code"
              maxlength="4"
              @input="onDigitInput(index - 1, $event)"
              @keydown="onDigitKeydown(index - 1, $event)"
            >
          </div>

          <p v-if="codeError" class="wf-mob-error" role="alert">{{ codeError }}</p>
          <p v-else class="wf-mob-subhint">{{ t('workflow.mobile.pasteHint') }}</p>

          <n-button
            type="primary"
            size="large"
            block
            class="wf-mob-primary-btn"
            :loading="unlocking"
            :disabled="!canUnlock"
            @click="submitUnlock()"
          >
            {{ unlocking ? t('workflow.mobile.unlocking') : t('workflow.mobile.unlock') }}
          </n-button>

          <div class="wf-mob-meta-foot">
            <span v-if="attemptsLeft != null">{{ t('workflow.mobile.attemptsLeft', { count: attemptsLeft }) }}</span>
            <span v-if="envelope.expiresAtUtc">
              {{ t('workflow.mobile.expiresAt', { time: formatWorkflowDateTime(envelope.expiresAtUtc, 'minute') }) }}
            </span>
          </div>
        </section>

        <section v-else-if="envelope?.state === 'pending' && pending" class="wf-mob-pending">
          <div class="wf-mob-card">
            <div class="wf-mob-header">
              <div>
                <h1 class="wf-mob-title">{{ pending.definitionName }}</h1>
                <div class="wf-mob-subtitle">
                  <span v-if="pending.businessKey">{{ pending.businessKey }}</span>
                  <span v-if="pending.starterName">{{ pending.starterName }}</span>
                </div>
              </div>
              <n-tag type="info" size="small" :bordered="false" round>
                {{ pending.nodeName }}
              </n-tag>
            </div>
            <div v-if="pending.taskCreateTime" class="wf-mob-wait">
              {{ formatWaiting(pending.taskCreateTime) }}
            </div>

            <n-alert
              v-if="pending.requiresDesktopForm"
              type="warning"
              :bordered="false"
              class="wf-mob-alert"
            >
              {{ t('workflow.mobile.desktopRequired') }}
            </n-alert>

            <dl v-if="pending.summaryFields?.length" class="wf-mob-fields">
              <div
                v-for="field in pending.summaryFields"
                :key="field.key"
                :class="['wf-mob-field', { 'is-money': field.kind === 'money' }]"
              >
                <dt>{{ field.label }}</dt>
                <dd>{{ field.value || '—' }}</dd>
              </div>
            </dl>
          </div>

          <div v-if="pending.attachments?.length" class="wf-mob-card">
            <h2 class="wf-mob-section-title">{{ t('workflow.mobile.attachments') }}</h2>
            <div class="wf-mob-attachments">
              <div v-for="att in pending.attachments" :key="String(att.id)" class="wf-mob-att-row">
                <div class="wf-mob-att-info">
                  <span class="wf-mob-att-name">{{ att.originalName }}</span>
                  <span class="wf-mob-att-meta">{{ att.fieldLabel }} · {{ formatFileSize(att.sizeBytes) }}</span>
                </div>
                <div class="wf-mob-att-actions">
                  <n-button
                    v-if="att.viewUrl && (att.previewKind === 'image' || att.previewKind === 'pdf')"
                    size="small"
                    secondary
                    @click="previewItem = att"
                  >
                    {{ t('workflow.mobile.preview') }}
                  </n-button>
                  <n-button
                    v-if="att.viewUrl"
                    tag="a"
                    :href="resolveAssetUrl(att.viewUrl)"
                    target="_blank"
                    rel="noopener noreferrer"
                    size="small"
                    quaternary
                  >
                    {{ t('workflow.mobile.download') }}
                  </n-button>
                </div>
              </div>
            </div>
          </div>

          <footer class="wf-mob-footer">
            <n-button
              v-if="pending.canReject !== false"
              size="large"
              type="error"
              secondary
              class="wf-mob-action-btn"
              @click="openDecision('reject')"
            >
              {{ actionLabel('reject') }}
            </n-button>
            <n-button
              v-if="pending.canReturn"
              size="large"
              class="wf-mob-action-btn"
              @click="openDecision('return')"
            >
              {{ actionLabel('return') }}
            </n-button>
            <n-button
              v-if="pending.canApprove !== false"
              size="large"
              type="primary"
              class="wf-mob-action-btn wf-mob-action-grow"
              :disabled="Boolean(pending.requiresDesktopForm)"
              @click="openDecision('approve')"
            >
              {{ actionLabel('approve') }}
            </n-button>
          </footer>
        </section>

        <section v-else-if="envelope?.state === 'receipt' && receipt" class="wf-mob-card">
          <n-result
            :status="receipt.outcome === 'instanceClosed' ? 'info' : 'success'"
            :title="receiptTitle"
            :description="envelope.definitionName || undefined"
          />
          <dl class="wf-mob-fields wf-mob-receipt-list">
            <div v-if="receipt.myAction != null" class="wf-mob-field">
              <dt>{{ t('workflow.mobile.receiptActionLabel') }}</dt>
              <dd>{{ t(`workflow.action.${taskActionKey(receipt.myAction)}`, String(receipt.myAction)) }}</dd>
            </div>
            <div v-if="receipt.actedAt" class="wf-mob-field">
              <dt>{{ t('workflow.mobile.receiptTimeLabel') }}</dt>
              <dd>{{ formatWorkflowDateTime(receipt.actedAt, 'minute') }}</dd>
            </div>
            <div v-if="receipt.myComment" class="wf-mob-field">
              <dt>{{ t('workflow.mobile.receiptCommentLabel') }}</dt>
              <dd>{{ receipt.myComment }}</dd>
            </div>
          </dl>
          <p v-if="receipt.currentNodeSummary" class="wf-mob-receipt-node">
            {{ t('workflow.mobile.receiptCurrentNode', { node: receipt.currentNodeSummary }) }}
          </p>
        </section>
      </n-spin>
    </div>

    <n-modal
      v-model:show="actionSheetOpen"
      preset="card"
      :title="actionLabel(activeAction)"
      style="width: min(440px, calc(100vw - 24px))"
    >
      <div class="wf-mob-sheet">
        <div v-if="activeAction === 'return' && pending?.returnPolicy === 'any' && returnTargetOptions.length" class="wf-mob-sheet-row">
          <label class="wf-mob-sheet-label">{{ t('workflow.mobile.returnTarget') }}</label>
          <n-select v-model:value="targetNodeId" :options="returnTargetOptions" />
        </div>

        <div class="wf-mob-chips">
          <button
            v-for="phrase in quickPhrases"
            :key="phrase"
            type="button"
            class="wf-mob-chip"
            @click="pickQuickPhrase(phrase)"
          >
            {{ phrase }}
          </button>
        </div>

        <n-input
          v-model:value="comment"
          type="textarea"
          :rows="3"
          :maxlength="1000"
          show-count
          :placeholder="needComment ? t('workflow.mobile.commentRequiredPlaceholder') : t('workflow.mobile.commentPlaceholder')"
        />

        <n-button
          block
          size="large"
          :type="activeAction === 'reject' ? 'error' : 'primary'"
          :loading="submitting"
          class="wf-mob-primary-btn"
          @click="submitDecision"
        >
          {{ confirmButtonLabel }}
        </n-button>
      </div>
    </n-modal>

    <n-modal
      :show="previewItem !== null"
      preset="card"
      :title="previewItem?.originalName || t('workflow.mobile.preview')"
      style="width: min(720px, calc(100vw - 20px))"
      @update:show="(show) => { if (!show) previewItem = null }"
    >
      <div v-if="previewItem?.viewUrl" class="wf-mob-preview">
        <img
          v-if="previewItem.previewKind === 'image'"
          :src="resolveAssetUrl(previewItem.viewUrl)"
          :alt="previewItem.originalName"
          referrerpolicy="no-referrer"
          class="wf-mob-preview-img"
        >
        <iframe
          v-else-if="previewItem.previewKind === 'pdf'"
          :src="resolveAssetUrl(previewItem.viewUrl)"
          :title="previewItem.originalName"
          referrerpolicy="no-referrer"
          class="wf-mob-preview-pdf"
        />
      </div>
    </n-modal>
  </main>
</template>

<style scoped>
.wf-mob-page {
  min-height: 100dvh;
  background: var(--color-bg, #f4f6f9);
  padding: 20px 16px calc(92px + env(safe-area-inset-bottom));
  display: flex;
  justify-content: center;
  box-sizing: border-box;
}
.wf-mob-shell {
  width: 100%;
  max-width: 480px;
  min-width: 0;
  overflow-wrap: anywhere;
}
.wf-mob-font {
  margin-bottom: 14px;
}
.wf-mob-font summary {
  display: flex;
  align-items: center;
  gap: 8px;
  min-height: 40px;
  cursor: pointer;
  color: var(--color-primary);
}
.wf-mob-font summary::-webkit-details-marker {
  display: none;
}
.wf-mob-font summary::after {
  content: '';
  width: 6px;
  height: 6px;
  border: solid currentColor;
  border-width: 0 2px 2px 0;
  transform: rotate(45deg);
  margin: 0 4px 3px 0;
}
.wf-mob-font[open] summary::after {
  transform: rotate(225deg);
  margin-bottom: -3px;
}
.wf-mob-brand {
  flex: 1;
  font-size: var(--font-size-sm);
  font-weight: 600;
  letter-spacing: 0.04em;
  color: var(--color-text-secondary, #64748b);
}
.wf-mob-card {
  background: var(--color-surface, #ffffff);
  border: 1px solid var(--color-border, #e5e7eb);
  border-radius: 16px;
  padding: 20px;
  box-shadow: 0 6px 24px rgba(15, 23, 42, 0.05);
}
.wf-mob-pending {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 12px;
}
.wf-mob-lock {
  text-align: center;
  padding: 28px 22px;
}
.wf-mob-lock-badge {
  display: inline-flex;
  padding: 4px 12px;
  border-radius: 999px;
  background: var(--color-fill, #eef2ff);
  color: var(--color-primary, #2563eb);
  font-size: var(--font-size-xs);
  font-weight: 600;
  margin-bottom: 12px;
}
.wf-mob-heading {
  margin: 0 0 8px;
  font-size: var(--font-size-lg);
  line-height: 1.3;
  color: var(--color-text-primary, #0f172a);
}
.wf-mob-hint {
  margin: 0 0 22px;
  font-size: var(--font-size-base);
  color: var(--color-text-secondary, #475569);
}
.wf-mob-code-row {
  display: flex;
  justify-content: center;
  gap: 12px;
  margin-bottom: 10px;
}
.wf-mob-code-box {
  width: 54px;
  min-width: 0;
  height: 62px;
  border-radius: 12px;
  border: 1.5px solid var(--color-border, #cbd5e1);
  background: var(--color-bg, #f8fafc);
  font-size: calc(var(--font-size-xl) + 4px);
  font-weight: 700;
  text-align: center;
  color: var(--color-text-primary, #0f172a);
  outline: none;
  transition: border-color 0.15s ease, box-shadow 0.15s ease;
}
.wf-mob-code-box:focus {
  border-color: var(--color-primary, #2563eb);
  box-shadow: 0 0 0 3px rgba(37, 99, 235, 0.14);
  background: #ffffff;
}
.wf-mob-subhint {
  margin: 0 0 18px;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary, #94a3b8);
}
.wf-mob-error {
  margin: 0 0 18px;
  font-size: var(--font-size-sm);
  color: var(--color-danger, #dc2626);
}
.wf-mob-primary-btn {
  height: 48px;
  border-radius: 12px;
  font-weight: 600;
}
.wf-mob-meta-foot {
  margin-top: 14px;
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary, #94a3b8);
}
.wf-mob-header {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
}
.wf-mob-header .n-tag {
  max-width: 100%;
  height: auto;
  white-space: normal;
  line-height: 1.5;
}
.wf-mob-title {
  margin: 0;
  font-size: calc(var(--font-size-lg) - 1px);
  line-height: 1.3;
  color: var(--color-text-primary, #0f172a);
}
.wf-mob-subtitle {
  margin-top: 6px;
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary, #64748b);
}
.wf-mob-wait {
  margin-top: 8px;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary, #94a3b8);
}
.wf-mob-alert {
  margin-top: 14px;
}
.wf-mob-fields {
  margin: 16px 0 0;
  display: grid;
  gap: 12px;
}
.wf-mob-field {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 16px;
  padding-bottom: 10px;
  border-bottom: 1px dashed var(--color-border, #e2e8f0);
}
.wf-mob-field:last-child {
  border-bottom: none;
  padding-bottom: 0;
}
.wf-mob-field dt {
  margin: 0;
  max-width: 45%;
  flex-shrink: 0;
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary, #64748b);
}
.wf-mob-field dd {
  margin: 0;
  font-size: var(--font-size-base);
  color: var(--color-text-primary, #0f172a);
  text-align: right;
  word-break: break-word;
}
.wf-mob-field.is-money dd {
  font-size: var(--font-size-lg);
  font-weight: 700;
  font-variant-numeric: tabular-nums;
}
.wf-mob-section-title {
  margin: 0 0 12px;
  font-size: var(--font-size-base);
  font-weight: 600;
  color: var(--color-text-primary, #0f172a);
}
.wf-mob-attachments {
  display: grid;
  gap: 10px;
}
.wf-mob-att-row {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  padding: 10px 12px;
  border-radius: 10px;
  background: var(--color-fill, #f8fafc);
}
.wf-mob-att-info {
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.wf-mob-att-name {
  font-size: var(--font-size-sm);
  font-weight: 500;
  color: var(--color-text-primary, #0f172a);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.wf-mob-att-meta {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary, #94a3b8);
}
.wf-mob-att-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}
.wf-mob-footer {
  position: fixed;
  left: 0;
  right: 0;
  bottom: 0;
  display: flex;
  justify-content: center;
  gap: 6px;
  padding: 12px 10px calc(12px + env(safe-area-inset-bottom));
  background: rgba(255, 255, 255, 0.94);
  backdrop-filter: blur(10px);
  border-top: 1px solid var(--color-border, #e5e7eb);
}
.wf-mob-footer .wf-mob-action-btn {
  height: 48px;
  min-width: 0;
  padding-inline: clamp(4px, 4vw - 8px, 16px);
  font-size: var(--font-size-base);
  border-radius: 12px;
  font-weight: 600;
}
.wf-mob-action-grow {
  flex: 1 0 auto;
  max-width: 240px;
}
.wf-mob-receipt-list {
  margin-top: 8px;
}
.wf-mob-receipt-node {
  margin: 14px 0 0;
  text-align: center;
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary, #64748b);
}
.wf-mob-sheet {
  display: grid;
  gap: 12px;
}
.wf-mob-sheet-row {
  display: grid;
  gap: 6px;
}
.wf-mob-sheet-label {
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary, #64748b);
}
.wf-mob-chips {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.wf-mob-chip {
  padding: 6px 12px;
  border-radius: 999px;
  border: 1px solid var(--color-border, #cbd5e1);
  background: var(--color-fill, #f8fafc);
  color: var(--color-text-primary, #0f172a);
  font-size: var(--font-size-xs);
  cursor: pointer;
}
.wf-mob-preview {
  display: flex;
  justify-content: center;
}
.wf-mob-preview-img {
  max-width: 100%;
  max-height: 75vh;
  border-radius: 8px;
  object-fit: contain;
}
.wf-mob-preview-pdf {
  width: 100%;
  height: 75vh;
  border: none;
  border-radius: 8px;
}
</style>

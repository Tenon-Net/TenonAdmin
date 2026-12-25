// 移动端免登分享审批页（Issue #101）。
// 路由：/m/approve/:token?（公开独立整屏页，不依赖后台会话与壳布局）。
// 安全：提取凭证后立即经 history.replaceState 清理地址栏；解锁票据仅存 sessionStorage。
import { useCallback, useEffect, useRef, useState, type ClipboardEvent, type KeyboardEvent } from 'react'
import { Alert, App, Button, Input, Modal, Result, Select, Spin, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { useLocation, useParams } from 'react-router-dom'
import { ApiError } from '@/api'
import { wfMobilePublicApi } from '@/api/workflow'
import { formatDateTime } from '@/workflow/statusLabels'
import { translateError } from '@/utils/error'
import type { WfMobileAttachment, WfMobileEnvelope } from '@/types/workflow'
import './ApprovePage.css'

const TOKEN_STORAGE_KEY = 'tenon_wf_mobile_token'
const API_BASE = (import.meta.env.VITE_API_BASE ?? '').replace(/\/+$/, '')

type MobileAction = 'approve' | 'return' | 'reject'

const ACTION_KEY_MAP: Record<number, string> = {
  1: 'approve',
  2: 'reject',
  3: 'transfer',
  4: 'return',
  5: 'delegate',
  6: 'cancel',
  7: 'adminForceTransfer',
  8: 'adminTerminate',
  9: 'adminSkipNode',
  10: 'timeout',
  11: 'nobody',
  12: 'addSign',
  13: 'removeSign',
  14: 'takeBack',
  15: 'adminForceReturn',
}

function ticketStorageKey(rawToken: string): string {
  return `tenon_wf_mobile_ticket:${rawToken.slice(0, 12)}`
}

function readTokenFromLocation(paramToken: string | undefined, search: string, hash: string): string {
  if (paramToken?.trim()) return paramToken.trim()
  const queryToken = new URLSearchParams(search).get('t')?.trim()
  if (queryToken) return queryToken
  const rawHash = hash || (typeof window !== 'undefined' ? window.location.hash : '')
  if (rawHash) {
    const match = rawHash.match(/[#&?]t=([^&]+)/)
    if (match?.[1]) {
      try {
        return decodeURIComponent(match[1]).trim()
      } catch {
        return match[1].trim()
      }
    }
  }
  return ''
}

function resolveInitialToken(paramToken: string | undefined, search: string, hash: string): string {
  const fromUrl = readTokenFromLocation(paramToken, search, hash)
  if (fromUrl) {
    try {
      sessionStorage.setItem(TOKEN_STORAGE_KEY, fromUrl)
    } catch {
      // sessionStorage 不可用时仅在内存持有。
    }
    if (typeof window !== 'undefined' && typeof window.history?.replaceState === 'function') {
      window.history.replaceState(null, '', '/m/approve')
    }
    return fromUrl
  }
  try {
    return sessionStorage.getItem(TOKEN_STORAGE_KEY)?.trim() ?? ''
  } catch {
    return ''
  }
}

function readStoredTicket(rawToken: string): string | null {
  try {
    return sessionStorage.getItem(ticketStorageKey(rawToken))
  } catch {
    return null
  }
}

function writeStoredTicket(rawToken: string, ticket: string | null) {
  try {
    if (ticket) sessionStorage.setItem(ticketStorageKey(rawToken), ticket)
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

function createRequestId(): string {
  const rand = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID().replace(/-/g, '')
    : `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 10)}`
  return `mob-${rand}`.slice(0, 64)
}

export default function MobileApprovePage() {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const { token: paramToken } = useParams<{ token?: string }>()
  const { search, hash } = useLocation()

  const [token] = useState(() => resolveInitialToken(paramToken, search, hash))
  const [unlockTicket, setUnlockTicket] = useState<string | null>(() => (token ? readStoredTicket(token) : null))
  const [loading, setLoading] = useState(Boolean(token))
  const [unlocking, setUnlocking] = useState(false)
  const [submitting, setSubmitting] = useState(false)
  const [envelope, setEnvelope] = useState<WfMobileEnvelope | null>(null)
  const [pageError, setPageError] = useState<string | null>(null)

  const [digits, setDigits] = useState<string[]>(['', '', '', ''])
  const digitRefs = useRef<Array<HTMLInputElement | null>>([null, null, null, null])
  const [codeError, setCodeError] = useState<string | null>(null)
  const [attemptsLeft, setAttemptsLeft] = useState<number | null>(null)

  const [sheetOpen, setSheetOpen] = useState(false)
  const [activeAction, setActiveAction] = useState<MobileAction>('approve')
  const [comment, setComment] = useState('')
  const [targetNodeId, setTargetNodeId] = useState<string | null>(null)
  const [requestId, setRequestId] = useState('')

  const [previewItem, setPreviewItem] = useState<WfMobileAttachment | null>(null)

  const setStoredTicket = useCallback((rawToken: string, value: string | null) => {
    setUnlockTicket(value)
    writeStoredTicket(rawToken, value)
  }, [])

  const loadEnvelope = useCallback(async (ticketOverride?: string | null) => {
    if (!token) {
      setLoading(false)
      return
    }
    setLoading(true)
    setPageError(null)
    try {
      const effectiveTicket = ticketOverride === undefined ? unlockTicket : ticketOverride
      const data = await wfMobilePublicApi.envelope(token, effectiveTicket)
      setEnvelope(data)
      setAttemptsLeft(data.attemptsLeft == null ? null : Number(data.attemptsLeft))
      if (data.state === 'locked') {
        setStoredTicket(token, null)
        setTimeout(() => digitRefs.current[0]?.focus(), 0)
      }
    } catch (e) {
      setPageError(translateError(e))
    } finally {
      setLoading(false)
    }
  }, [token, unlockTicket, setStoredTicket])

  const initialLoadedRef = useRef(false)
  useEffect(() => {
    if (initialLoadedRef.current) return
    initialLoadedRef.current = true
    void loadEnvelope()
  }, [loadEnvelope])

  const clearDigits = useCallback(() => {
    setDigits(['', '', '', ''])
    setTimeout(() => digitRefs.current[0]?.focus(), 0)
  }, [])

  const submitUnlock = useCallback(async (codeOverride?: string) => {
    const finalCode = (codeOverride ?? digits.join('')).trim()
    if (!token || !/^\d{4}$/.test(finalCode) || unlocking) return
    setUnlocking(true)
    setCodeError(null)
    try {
      const result = await wfMobilePublicApi.unlock(token, finalCode)
      setStoredTicket(token, result.unlockTicket)
      setEnvelope(result.envelope)
      setDigits(['', '', '', ''])
    } catch (e) {
      const text = translateError(e)
      setCodeError(text)
      if (e instanceof ApiError) {
        if (e.code === 48060) {
          setEnvelope((current) => (current ? { ...current, state: 'lockedOut' } : { state: 'lockedOut' }))
          setStoredTicket(token, null)
          return
        }
        if (e.code === 48061 && e.args?.attemptsLeft != null) {
          setAttemptsLeft(Number(e.args.attemptsLeft))
        }
        if (e.code === 48059) {
          await loadEnvelope(null)
          return
        }
      }
      clearDigits()
    } finally {
      setUnlocking(false)
    }
  }, [digits, token, unlocking, setStoredTicket, loadEnvelope, clearDigits])

  const applyPastedCode = (text: string) => {
    const matched = text.match(/\d{4}/)?.[0] ?? text.replace(/\D/g, '').slice(0, 4)
    if (!matched) return
    const next = ['', '', '', '']
    for (let i = 0; i < Math.min(4, matched.length); i += 1) {
      next[i] = matched[i] ?? ''
    }
    setDigits(next)
    setCodeError(null)
    if (matched.length === 4) {
      void submitUnlock(matched)
    } else {
      digitRefs.current[matched.length]?.focus()
    }
  }

  const onDigitChange = (index: number, rawValue: string) => {
    const cleaned = rawValue.replace(/\D/g, '')
    if (cleaned.length > 1) {
      applyPastedCode(cleaned)
      return
    }
    const next = [...digits]
    next[index] = cleaned
    setDigits(next)
    setCodeError(null)
    if (cleaned && index < 3) {
      digitRefs.current[index + 1]?.focus()
    }
    if (next.join('').length === 4) {
      void submitUnlock(next.join(''))
    }
  }

  const onDigitKeyDown = (index: number, event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Backspace' && !digits[index] && index > 0) {
      const next = [...digits]
      next[index - 1] = ''
      setDigits(next)
      digitRefs.current[index - 1]?.focus()
    } else if (event.key === 'Enter' && /^\d{4}$/.test(digits.join('')) && !unlocking) {
      void submitUnlock(digits.join(''))
    }
  }

  const onDigitPaste = (event: ClipboardEvent<HTMLDivElement>) => {
    const text = event.clipboardData?.getData('text') ?? ''
    if (!text) return
    event.preventDefault()
    applyPastedCode(text)
  }

  const pending = envelope?.pending ?? null
  const receipt = envelope?.receipt ?? null
  const terminalState = !token
    ? 'noToken'
    : envelope?.state && ['disabled', 'invalid', 'expired', 'revoked', 'lockedOut'].includes(envelope.state)
      ? envelope.state
      : null

  const formatWaiting = (iso: string | undefined) => {
    if (!iso) return ''
    const ts = Date.parse(iso)
    if (!Number.isFinite(ts)) return ''
    const mins = Math.max(0, Math.floor((Date.now() - ts) / 60_000))
    if (mins < 1) return t('workflow.mobile.waitingNow')
    if (mins < 60) return t('workflow.mobile.waiting', { duration: t('workflow.mobile.minutes', { n: mins }) })
    if (mins < 1440) return t('workflow.mobile.waiting', { duration: t('workflow.mobile.hours', { n: Math.floor(mins / 60) }) })
    return t('workflow.mobile.waiting', { duration: t('workflow.mobile.days', { n: Math.floor(mins / 1440) }) })
  }

  const actionLabel = (kind: MobileAction) => {
    const labels = pending?.buttonLabels
    const custom = kind === 'approve' ? labels?.approve : kind === 'reject' ? labels?.reject : labels?.return
    return custom?.trim() || t(`workflow.mobile.${kind}`)
  }

  const receiptTitle = receipt?.outcome === 'actedByMe'
    ? t('workflow.mobile.receiptActedByMe')
    : receipt?.outcome === 'returned'
      ? t('workflow.mobile.receiptReturned')
      : receipt?.outcome === 'instanceClosed'
        ? t('workflow.mobile.receiptClosed')
        : t('workflow.mobile.receiptHandledByOther')

  const needComment = activeAction === 'reject' || activeAction === 'return'
  const rawPhrases = t(activeAction === 'approve' ? 'workflow.mobile.quickApprove' : 'workflow.mobile.quickReturn', {
    returnObjects: true,
  })
  const quickPhrases = Array.isArray(rawPhrases) ? rawPhrases.map(String) : []

  const openDecision = (kind: MobileAction) => {
    setActiveAction(kind)
    setComment('')
    setTargetNodeId(pending?.returnTargets?.[0]?.nodeId ?? null)
    setRequestId(createRequestId())
    setSheetOpen(true)
  }

  const submitDecision = async () => {
    if (!token || !unlockTicket || submitting) return
    if (needComment && !comment.trim()) {
      message.warning(t('workflow.mobile.commentRequiredPlaceholder'))
      return
    }
    setSubmitting(true)
    try {
      const updated = await wfMobilePublicApi.decide(token, unlockTicket, {
        action: activeAction,
        comment: comment.trim() || null,
        targetNodeId: activeAction === 'return' && pending?.returnPolicy === 'any' ? targetNodeId : null,
        requestId,
      })
      setEnvelope(updated)
      setSheetOpen(false)
      message.success(t('common.success'))
    } catch (e) {
      message.error(translateError(e))
      if (e instanceof ApiError && (e.code === 48062 || e.code === 48059 || e.code === 48060)) {
        setStoredTicket(token, null)
        setSheetOpen(false)
        await loadEnvelope(null)
      }
    } finally {
      setSubmitting(false)
    }
  }

  const confirmButtonLabel = activeAction === 'approve'
    ? t('workflow.mobile.confirmApprove')
    : activeAction === 'reject'
      ? t('workflow.mobile.confirmReject')
      : t('workflow.mobile.confirmReturn')

  return (
    <main className="wf-mob-page">
      <div className="wf-mob-shell">
        <div className="wf-mob-brand">{t('workflow.mobile.title')}</div>

        <Spin spinning={loading}>
          {pageError ? (
            <div className="wf-mob-card">
              <Result
                status="error"
                title={pageError}
                extra={
                  <Button type="primary" onClick={() => void loadEnvelope()}>
                    {t('workflow.detail.retry')}
                  </Button>
                }
              />
            </div>
          ) : terminalState ? (
            <div className="wf-mob-card">
              <Result
                status={terminalState === 'lockedOut' ? 'error' : 'warning'}
                title={t(`workflow.mobile.${terminalState}`)}
              />
            </div>
          ) : envelope?.state === 'locked' ? (
            <section className="wf-mob-card wf-mob-lock">
              <div className="wf-mob-lock-badge">{envelope.nodeName || t('workflow.node.approval')}</div>
              <h1 className="wf-mob-heading">{t('workflow.mobile.enterCodeTitle')}</h1>
              <p className="wf-mob-hint">
                {t('workflow.mobile.envelopeHint', {
                  name: envelope.definitionName || t('workflow.mobile.title'),
                  assignee: envelope.maskedAssigneeName || '*',
                })}
              </p>

              <div className="wf-mob-code-row" onPaste={onDigitPaste}>
                {[0, 1, 2, 3].map((idx) => (
                  <input
                    key={idx}
                    ref={(el) => { digitRefs.current[idx] = el }}
                    value={digits[idx]}
                    aria-label={`${t('workflow.mobile.enterCodeTitle')} ${idx + 1}`}
                    disabled={unlocking}
                    className="wf-mob-code-box"
                    type="text"
                    inputMode="numeric"
                    autoComplete="one-time-code"
                    maxLength={4}
                    onChange={(e) => onDigitChange(idx, e.target.value)}
                    onKeyDown={(e) => onDigitKeyDown(idx, e)}
                  />
                ))}
              </div>

              {codeError ? (
                <p className="wf-mob-error" role="alert">{codeError}</p>
              ) : (
                <p className="wf-mob-subhint">{t('workflow.mobile.pasteHint')}</p>
              )}

              <Button
                type="primary"
                size="large"
                block
                className="wf-mob-primary-btn"
                loading={unlocking}
                disabled={!/^\d{4}$/.test(digits.join('')) || unlocking}
                onClick={() => void submitUnlock()}
              >
                {unlocking ? t('workflow.mobile.unlocking') : t('workflow.mobile.unlock')}
              </Button>

              <div className="wf-mob-meta-foot">
                {attemptsLeft != null ? <span>{t('workflow.mobile.attemptsLeft', { count: attemptsLeft })}</span> : null}
                {envelope.expiresAtUtc ? (
                  <span>{t('workflow.mobile.expiresAt', { time: formatDateTime(envelope.expiresAtUtc) })}</span>
                ) : null}
              </div>
            </section>
          ) : envelope?.state === 'pending' && pending ? (
            <section className="wf-mob-pending">
              <div className="wf-mob-card">
                <div className="wf-mob-header">
                  <div>
                    <h1 className="wf-mob-title">{pending.definitionName}</h1>
                    <div className="wf-mob-subtitle">
                      {pending.businessKey ? <span>{pending.businessKey}</span> : null}
                      {pending.starterName ? <span>{pending.starterName}</span> : null}
                    </div>
                  </div>
                  <Tag color="processing" variant="filled">{pending.nodeName}</Tag>
                </div>
                {pending.taskCreateTime ? (
                  <div className="wf-mob-wait">{formatWaiting(pending.taskCreateTime)}</div>
                ) : null}

                {pending.requiresDesktopForm ? (
                  <Alert
                    type="warning"
                    showIcon
                    className="wf-mob-alert"
                    title={t('workflow.mobile.desktopRequired')}
                  />
                ) : null}

                {pending.summaryFields?.length ? (
                  <dl className="wf-mob-fields">
                    {pending.summaryFields.map((field) => (
                      <div key={field.key} className={`wf-mob-field${field.kind === 'money' ? ' is-money' : ''}`}>
                        <dt>{field.label}</dt>
                        <dd>{field.value || '—'}</dd>
                      </div>
                    ))}
                  </dl>
                ) : null}
              </div>

              {pending.attachments?.length ? (
                <div className="wf-mob-card">
                  <h2 className="wf-mob-section-title">{t('workflow.mobile.attachments')}</h2>
                  <div className="wf-mob-attachments">
                    {pending.attachments.map((att) => (
                      <div key={String(att.id)} className="wf-mob-att-row">
                        <div className="wf-mob-att-info">
                          <span className="wf-mob-att-name">{att.originalName}</span>
                          <span className="wf-mob-att-meta">{att.fieldLabel} · {formatFileSize(att.sizeBytes)}</span>
                        </div>
                        <div className="wf-mob-att-actions">
                          {att.viewUrl && (att.previewKind === 'image' || att.previewKind === 'pdf') ? (
                            <Button size="small" onClick={() => setPreviewItem(att)}>
                              {t('workflow.mobile.preview')}
                            </Button>
                          ) : null}
                          {att.viewUrl ? (
                            <Button
                              size="small"
                              type="link"
                              href={resolveAssetUrl(att.viewUrl)}
                              target="_blank"
                              rel="noopener noreferrer"
                            >
                              {t('workflow.mobile.download')}
                            </Button>
                          ) : null}
                        </div>
                      </div>
                    ))}
                  </div>
                </div>
              ) : null}

              <footer className="wf-mob-footer">
                {pending.canReject !== false ? (
                  <Button
                    size="large"
                    danger
                    className="wf-mob-action-btn"
                    onClick={() => openDecision('reject')}
                  >
                    {actionLabel('reject')}
                  </Button>
                ) : null}
                {pending.canReturn ? (
                  <Button
                    size="large"
                    className="wf-mob-action-btn"
                    onClick={() => openDecision('return')}
                  >
                    {actionLabel('return')}
                  </Button>
                ) : null}
                {pending.canApprove !== false ? (
                  <Button
                    size="large"
                    type="primary"
                    className="wf-mob-action-btn wf-mob-action-grow"
                    disabled={Boolean(pending.requiresDesktopForm)}
                    onClick={() => openDecision('approve')}
                  >
                    {actionLabel('approve')}
                  </Button>
                ) : null}
              </footer>
            </section>
          ) : envelope?.state === 'receipt' && receipt ? (
            <section className="wf-mob-card">
              <Result
                status={receipt.outcome === 'instanceClosed' ? 'info' : 'success'}
                title={receiptTitle}
                subTitle={envelope.definitionName || undefined}
              />
              <dl className="wf-mob-fields wf-mob-receipt-list">
                {receipt.myAction != null ? (
                  <div className="wf-mob-field">
                    <dt>{t('workflow.mobile.receiptActionLabel')}</dt>
                    <dd>{t(`workflow.action.${ACTION_KEY_MAP[Number(receipt.myAction)] ?? 'unknown'}`, String(receipt.myAction))}</dd>
                  </div>
                ) : null}
                {receipt.actedAt ? (
                  <div className="wf-mob-field">
                    <dt>{t('workflow.mobile.receiptTimeLabel')}</dt>
                    <dd>{formatDateTime(receipt.actedAt)}</dd>
                  </div>
                ) : null}
                {receipt.myComment ? (
                  <div className="wf-mob-field">
                    <dt>{t('workflow.mobile.receiptCommentLabel')}</dt>
                    <dd>{receipt.myComment}</dd>
                  </div>
                ) : null}
              </dl>
              {receipt.currentNodeSummary ? (
                <p className="wf-mob-receipt-node">
                  {t('workflow.mobile.receiptCurrentNode', { node: receipt.currentNodeSummary })}
                </p>
              ) : null}
            </section>
          ) : null}
        </Spin>
      </div>

      <Modal
        open={sheetOpen}
        title={actionLabel(activeAction)}
        footer={null}
        width={440}
        onCancel={() => setSheetOpen(false)}
      >
        <div className="wf-mob-sheet">
          {activeAction === 'return' && pending?.returnPolicy === 'any' && (pending.returnTargets?.length ?? 0) > 0 ? (
            <div className="wf-mob-sheet-row">
              <label className="wf-mob-sheet-label">{t('workflow.mobile.returnTarget')}</label>
              <Select
                value={targetNodeId ?? undefined}
                options={(pending.returnTargets ?? []).map((item) => ({
                  label: item.nodeName || item.nodeId || '',
                  value: item.nodeId || '',
                }))}
                onChange={(value: string) => setTargetNodeId(value)}
              />
            </div>
          ) : null}

          <div className="wf-mob-chips">
            {quickPhrases.map((phrase) => (
              <button
                key={phrase}
                type="button"
                className="wf-mob-chip"
                onClick={() => setComment(phrase)}
              >
                {phrase}
              </button>
            ))}
          </div>

          <Input.TextArea
            value={comment}
            rows={3}
            maxLength={1000}
            showCount
            placeholder={needComment ? t('workflow.mobile.commentRequiredPlaceholder') : t('workflow.mobile.commentPlaceholder')}
            onChange={(e) => setComment(e.target.value)}
          />

          <Button
            block
            size="large"
            type="primary"
            danger={activeAction === 'reject'}
            loading={submitting}
            className="wf-mob-primary-btn"
            onClick={() => void submitDecision()}
          >
            {confirmButtonLabel}
          </Button>
        </div>
      </Modal>

      <Modal
        open={previewItem !== null}
        title={previewItem?.originalName || t('workflow.mobile.preview')}
        footer={null}
        width={720}
        onCancel={() => setPreviewItem(null)}
      >
        {previewItem?.viewUrl ? (
          <div className="wf-mob-preview">
            {previewItem.previewKind === 'image' ? (
              <img
                src={resolveAssetUrl(previewItem.viewUrl)}
                alt={previewItem.originalName}
                className="wf-mob-preview-img"
              />
            ) : previewItem.previewKind === 'pdf' ? (
              <iframe
                src={resolveAssetUrl(previewItem.viewUrl)}
                title={previewItem.originalName}
                className="wf-mob-preview-pdf"
              />
            ) : null}
          </div>
        ) : null}
      </Modal>
    </main>
  )
}

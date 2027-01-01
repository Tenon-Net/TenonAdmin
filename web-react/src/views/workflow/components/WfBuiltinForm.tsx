// 内置表单运行时:10 种控件的可编辑渲染、提交前校验与只读回放。对应 Vue 侧 WfBuiltinForm.vue。
// 受控组件:值住在 WfFormMount,这里只负责「能不能改」「怎么渲染」「校验结果落到哪个字段」。
import { forwardRef, useEffect, useImperativeHandle, useRef, useState } from 'react'
import { App, Button, DatePicker, Form, Input, InputNumber, Modal, Select, Space, Tag, Typography, Upload } from 'antd'
import dayjs from 'dayjs'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import { FileUpload } from '@/components/FileUpload'
import { UserSelect } from '@/components/UserSelect'
import { fileApi } from '@/api'
import { triggerBlobDownload } from '@/utils/download'
import { translateError } from '@/utils/error'
import type { FileUploadOutput } from '@/types/api'
import {
  formFieldAccess,
  formFieldValue,
  validateWfFormValues,
  type WfFormValueIssue,
  type WfFormValues,
} from '@/workflow/formRuntime'
import type { WfFormField, WfFormFieldPerm, WfFormOption, WfFormSchema } from '@/workflow/schema'

/** 发起 / 办理 / 查看:决定字段权限是否参与判定,以及控件是否可编辑。 */
export type WfFormMode = 'start' | 'approve' | 'view'

export interface WfBuiltinFormHandle {
  /** 提交前校验;返回 false 时错误已落到各字段下方。 */
  validate: () => boolean
}

export interface WfBuiltinFormProps {
  schema: WfFormSchema
  value: WfFormValues
  mode: WfFormMode
  permissions?: WfFormFieldPerm[] | null
  onChange: (values: WfFormValues) => void
}

const DATE_FORMAT = 'YYYY-MM-DD'
/** 与 formRuntime.isDateTime 的要求对齐:必须带 T 且以 Z 或 ±HH:mm 收尾。 */
const DATETIME_FORMAT = 'YYYY-MM-DD[T]HH:mm:ssZ'

const PREVIEW_BY_EXT: Record<string, 'image' | 'pdf'> = {
  png: 'image', jpg: 'image', jpeg: 'image', gif: 'image', webp: 'image', bmp: 'image', pdf: 'pdf',
}
const PREVIEW_BY_MIME: Record<string, 'image' | 'pdf'> = {
  'image/png': 'image',
  'image/jpeg': 'image',
  'image/gif': 'image',
  'image/webp': 'image',
  'image/bmp': 'image',
  'application/pdf': 'pdf',
}

function extensionOf(name: string): string {
  const index = name.lastIndexOf('.')
  return index >= 0 ? name.slice(index + 1).toLowerCase() : ''
}

/**
 * 用户 / 附件 Id 是后端 long 雪花:JSON 既可能给 number 也可能给十进制 string。
 * 判定与 formRuntime 内部的 isPositiveId 同规则(number 要求安全整数,string 要求十进制正整数),
 * 但**不做 Number() 强转** —— 19 位雪花过一遍 Number() 就掉精度,存回去是另一个文件。
 */
function normalizeId(raw: number | string | null | undefined): number | string | null {
  if (typeof raw === 'number') return Number.isSafeInteger(raw) && raw > 0 ? raw : null
  if (typeof raw === 'string' && /^[1-9]\d*$/.test(raw.trim())) return raw.trim()
  return null
}

function optionsOf(field: WfFormField): WfFormOption[] {
  return field.props && 'options' in field.props ? field.props.options : []
}

function numericPrecision(field: WfFormField): number | undefined {
  if (field.type === 'money') return 2
  return field.type === 'number' ? field.props?.precision : undefined
}

export const WfBuiltinForm = forwardRef<WfBuiltinFormHandle, WfBuiltinFormProps>(function WfBuiltinForm(
  { schema, value, mode, permissions, onChange },
  ref,
) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const [issues, setIssues] = useState<WfFormValueIssue[]>([])
  const [attachmentMeta, setAttachmentMeta] = useState<Record<string, { name?: string; viewUrl?: string }>>({})
  const [attachmentBusy, setAttachmentBusy] = useState<Record<string, 'preview' | 'download'>>({})
  const [attachmentErrors, setAttachmentErrors] = useState<Record<string, string>>({})
  const [previewState, setPreviewState] = useState<{
    id: string
    title: string
    url: string
    kind: 'image' | 'pdf'
    owned: boolean
  } | null>(null)
  const previewObjectUrlRef = useRef<string | null>(null)
  const valueRef = useRef(value)
  valueRef.current = value

  useEffect(() => () => {
    if (previewObjectUrlRef.current) {
      URL.revokeObjectURL(previewObjectUrlRef.current)
      previewObjectUrlRef.current = null
    }
  }, [])

  const canEdit = (field: WfFormField) =>
    mode === 'start' || (mode === 'approve' && formFieldAccess(field.key, permissions) === 'editable')

  const isHidden = (field: WfFormField) =>
    mode !== 'start' && formFieldAccess(field.key, permissions) === 'hidden'

  function replaceFieldIssue(field: WfFormField, snapshot: WfFormValues) {
    const found = validateWfFormValues(schema, snapshot, mode === 'start' ? undefined : permissions)
      .filter((issue) => issue.key === field.key)
    setIssues((prev) => [...prev.filter((issue) => issue.key !== field.key), ...found])
  }

  function updateValue(field: WfFormField, next: unknown) {
    if (!canEdit(field)) return
    const values: WfFormValues = { ...value }
    if (next === undefined) delete values[field.key]
    else values[field.key] = next
    valueRef.current = values
    // 金额/数字不再被控件静默夹到最小值;越界立刻标出,而不是等提交。
    if (field.type === 'number' || field.type === 'money') replaceFieldIssue(field, values)
    else setIssues((prev) => prev.filter((issue) => issue.key !== field.key))
    onChange(values)
  }

  function onFieldBlur(field: WfFormField) {
    if (!canEdit(field)) return
    replaceFieldIssue(field, valueRef.current)
  }

  useImperativeHandle(ref, () => ({
    validate: () => {
      // 发起态没有节点字段权限可言(权限挂在审批节点上),按全字段校验。
      const found = validateWfFormValues(schema, value, mode === 'start' ? undefined : permissions)
      setIssues(found)
      return found.length === 0
    },
  }), [schema, value, mode, permissions])

  function valueOf(field: WfFormField): unknown {
    return formFieldValue(field, value)
  }

  function stringValue(field: WfFormField): string | undefined {
    const raw = valueOf(field)
    if (typeof raw === 'string') return raw
    if (typeof raw === 'number' && Number.isFinite(raw)) return String(raw)
    return undefined
  }

  function numberValue(field: WfFormField): number | null {
    const raw = valueOf(field)
    if (typeof raw === 'number' && Number.isFinite(raw)) return raw
    if (typeof raw === 'string' && raw.trim() !== '') {
      const parsed = Number(raw)
      if (Number.isFinite(parsed)) return parsed
    }
    return null
  }

  function attachmentIds(field: WfFormField): Array<number | string> {
    const raw = valueOf(field)
    const list = field.type === 'attachment' && field.props?.multiple === true
      ? Array.isArray(raw) ? raw : []
      : [raw]
    return list
      .map((id) => normalizeId(id as number | string | null))
      .filter((id): id is number | string => id !== null)
  }

  function attachmentMaxCount(field: WfFormField): number {
    return field.type === 'attachment' && field.props?.multiple === true ? (field.props.maxCount ?? 20) : 1
  }

  function attachmentLabel(fileId: number | string): string {
    return attachmentMeta[String(fileId)]?.name || String(fileId)
  }

  function setAttachmentError(fileId: number | string, text: string | null) {
    const key = String(fileId)
    setAttachmentErrors((prev) => {
      const next = { ...prev }
      if (text) next[key] = text
      else delete next[key]
      return next
    })
  }

  function closePreview() {
    if (previewObjectUrlRef.current) {
      URL.revokeObjectURL(previewObjectUrlRef.current)
      previewObjectUrlRef.current = null
    }
    setPreviewState(null)
  }

  function openPreview(fileId: number | string, kind: 'image' | 'pdf', url: string, owned: boolean, title?: string) {
    const prevOwned = previewObjectUrlRef.current
    previewObjectUrlRef.current = owned ? url : null
    setPreviewState({
      id: String(fileId),
      title: title || attachmentLabel(fileId),
      url,
      kind,
      owned,
    })
    if (prevOwned && prevOwned !== url) URL.revokeObjectURL(prevOwned)
  }

  async function withAttachmentJob(fileId: number | string, kind: 'preview' | 'download', job: () => Promise<void>) {
    const key = String(fileId)
    if (attachmentBusy[key]) return
    setAttachmentBusy((prev) => ({ ...prev, [key]: kind }))
    setAttachmentError(fileId, null)
    try {
      await job()
    } catch (e) {
      const text = translateError(e)
      setAttachmentError(fileId, text)
      message.error(text)
    } finally {
      setAttachmentBusy((prev) => {
        const next = { ...prev }
        delete next[key]
        return next
      })
    }
  }

  async function previewAttachment(fileId: number | string) {
    await withAttachmentJob(fileId, 'preview', async () => {
      const key = String(fileId)
      const meta = attachmentMeta[key]
      const namedKind = meta?.name ? PREVIEW_BY_EXT[extensionOf(meta.name)] : undefined
      if (meta?.viewUrl && namedKind) {
        openPreview(fileId, namedKind, meta.viewUrl, false, meta.name)
        return
      }
      const downloaded = await fileApi.fetchDownload(fileId)
      const resolvedName = meta?.name || downloaded.fileName
      if (!meta?.name && downloaded.fileName) {
        setAttachmentMeta((prev) => ({ ...prev, [key]: { ...prev[key], name: downloaded.fileName } }))
      }
      const kind = PREVIEW_BY_MIME[downloaded.contentType] ?? (resolvedName ? PREVIEW_BY_EXT[extensionOf(resolvedName)] : undefined)
      if (!kind) {
        const text = t('workflow.form.previewUnsupported')
        setAttachmentError(fileId, text)
        message.warning(text)
        return
      }
      openPreview(fileId, kind, URL.createObjectURL(downloaded.blob), true, resolvedName)
    })
  }

  async function downloadAttachment(fileId: number | string) {
    await withAttachmentJob(fileId, 'download', async () => {
      const key = String(fileId)
      const downloaded = await fileApi.fetchDownload(fileId)
      if (downloaded.fileName) {
        setAttachmentMeta((prev) => ({
          ...prev,
          [key]: { ...prev[key], name: prev[key]?.name || downloaded.fileName },
        }))
      }
      triggerBlobDownload(downloaded.blob, downloaded.fileName || attachmentLabel(fileId))
    })
  }

  function beforeAttachmentUpload(field: WfFormField, file: File) {
    const maxSizeMb = field.type === 'attachment' ? (field.props?.maxSizeMb ?? 10) : undefined
    if (!maxSizeMb || file.size <= maxSizeMb * 1024 * 1024) return true
    message.error(t('error.file.tooLarge'))
    return Upload.LIST_IGNORE
  }

  function onUploaded(field: WfFormField, output: FileUploadOutput) {
    const id = normalizeId(output.id)
    if (id === null) return
    const key = String(id)
    setAttachmentMeta((prev) => ({
      ...prev,
      [key]: {
        name: output.originalName?.trim() || prev[key]?.name,
        viewUrl: output.viewUrl?.trim() || prev[key]?.viewUrl,
      },
    }))
    if (field.type !== 'attachment' || field.props?.multiple !== true) {
      updateValue(field, id)
      return
    }
    const maxCount = field.props?.maxCount ?? 20
    const ids = attachmentIds(field)
    if (!ids.some((current) => String(current) === String(id))) {
      updateValue(field, [...ids, id].slice(0, maxCount))
    }
  }

  function removeAttachment(field: WfFormField, id: number | string) {
    const ids = attachmentIds(field).filter((current) => String(current) !== String(id))
    updateValue(field, field.type === 'attachment' && field.props?.multiple === true ? ids : null)
  }

  function onUserChange(field: WfFormField, next: unknown) {
    if (field.type === 'user' && field.props?.multiple === true && Array.isArray(next)) {
      updateValue(field, next.slice(0, field.props.maxSelected ?? 20))
      return
    }
    updateValue(field, next)
  }

  function control(field: WfFormField, id: string) {
    const disabled = !canEdit(field)
    const placeholder = field.placeholder ?? undefined
    const readOnlyText = disabled
      ? { color: 'var(--color-text-primary)', WebkitTextFillColor: 'var(--color-text-primary)' }
      : undefined
    switch (field.type) {
      case 'text':
        return (
          <Input
            id={id} value={stringValue(field)} disabled={disabled} placeholder={placeholder}
            maxLength={field.props?.maxLength ?? 256}
            styles={readOnlyText ? { input: readOnlyText } : undefined}
            onChange={(e) => updateValue(field, e.target.value)}
            onBlur={() => onFieldBlur(field)}
          />
        )
      case 'textarea':
        return (
          <Input.TextArea
            id={id} value={stringValue(field)} disabled={disabled} placeholder={placeholder}
            rows={field.props?.rows ?? 4} maxLength={field.props?.maxLength ?? 4000}
            styles={readOnlyText ? { textarea: readOnlyText } : undefined}
            onChange={(e) => updateValue(field, e.target.value)}
            onBlur={() => onFieldBlur(field)}
          />
        )
      case 'number':
      case 'money':
        return (
          <InputNumber
            id={id} value={numberValue(field)} disabled={disabled} placeholder={placeholder}
            precision={numericPrecision(field)}
            style={{ width: '100%' }}
            styles={readOnlyText ? { input: readOnlyText } : undefined}
            onChange={(next) => updateValue(field, next ?? null)}
            onBlur={() => onFieldBlur(field)}
          />
        )
      case 'date':
        return (
          <DatePicker
            id={id} disabled={disabled} placeholder={placeholder} style={{ width: '100%' }}
            value={parseDate(stringValue(field))}
            onChange={(d) => updateValue(field, d ? d.format(DATE_FORMAT) : null)}
          />
        )
      case 'datetime':
        return (
          <DatePicker
            id={id} showTime disabled={disabled} placeholder={placeholder} style={{ width: '100%' }}
            value={parseDate(stringValue(field))}
            onChange={(d) => updateValue(field, d ? d.format(DATETIME_FORMAT) : null)}
          />
        )
      case 'select':
        return (
          <Select
            id={id} disabled={disabled} placeholder={placeholder} allowClear
            value={stringValue(field) ?? null}
            options={optionsOf(field)}
            onChange={(next: string | null) => updateValue(field, next ?? null)}
          />
        )
      case 'multiSelect':
        return (
          <Select
            id={id} mode="multiple" disabled={disabled} placeholder={placeholder}
            value={Array.isArray(valueOf(field)) ? (valueOf(field) as string[]) : []}
            options={optionsOf(field)}
            maxCount={field.props?.maxSelected}
            maxTagCount={field.props?.maxSelected}
            onChange={(next: string[]) => updateValue(field, next)}
          />
        )
      case 'user': {
        const multiple = field.props?.multiple === true
        const raw = valueOf(field)
        return (
          <UserSelect source="workflow"
            id={id} disabled={disabled} placeholder={placeholder}
            mode={multiple ? 'multiple' : undefined}
            value={multiple ? (Array.isArray(raw) ? (raw as Array<number | string>) : []) : ((raw as number | string | undefined) ?? undefined)}
            onChange={(next: unknown) => onUserChange(field, next)}
          />
        )
      }
      case 'attachment': {
        const ids = attachmentIds(field)
        const full = ids.length >= attachmentMaxCount(field)
        return (
          <Space orientation="vertical" size={8} style={{ width: '100%' }}>
            {!disabled && !full ? (
              <FileUpload
                accept={field.props?.accept}
                multiple={field.props?.multiple === true}
                maxCount={attachmentMaxCount(field) - ids.length}
                showUploadList={false}
                beforeUpload={(file) => beforeAttachmentUpload(field, file)}
                onUploaded={(output) => onUploaded(field, output)}
              >
                <Button size="small" icon={<AppIcon icon="ph:upload-simple" size={14} />}>{t('file.upload')}</Button>
              </FileUpload>
            ) : null}
            {ids.length > 0 ? (
              <Space orientation="vertical" size={6} style={{ width: '100%' }}>
                {ids.map((fileId) => {
                  const key = String(fileId)
                  const busy = attachmentBusy[key]
                  const err = attachmentErrors[key]
                  return (
                    <div key={key} data-testid={`wf-attachment-item-${key}`}>
                      <Space size={6} wrap>
                        <Tag
                          closable={!disabled}
                          onClose={() => removeAttachment(field, fileId)}
                        >
                          {attachmentLabel(fileId)}
                        </Tag>
                        <Button
                          type="link"
                          size="small"
                          loading={busy === 'preview'}
                          disabled={Boolean(busy && busy !== 'preview')}
                          onClick={() => void previewAttachment(fileId)}
                        >
                          {t('workflow.form.preview')}
                        </Button>
                        <Button
                          type="link"
                          size="small"
                          loading={busy === 'download'}
                          disabled={Boolean(busy && busy !== 'download')}
                          onClick={() => void downloadAttachment(fileId)}
                        >
                          {t('workflow.form.download')}
                        </Button>
                      </Space>
                      {err ? (
                        <div>
                          <Typography.Text type="danger" style={{ fontSize: 'var(--font-size-xs)' }}>{err}</Typography.Text>
                        </div>
                      ) : null}
                    </div>
                  )
                })}
              </Space>
            ) : disabled ? (
              <Typography.Text type="secondary">—</Typography.Text>
            ) : null}
          </Space>
        )
      }
    }
  }

  return (
    <>
      <Form layout="vertical" className="wf-builtin-form" component="div">
        {schema.fields.filter((field) => !isHidden(field)).map((field) => {
          const issue = issues.find((item) => item.key === field.key)
          const id = `wf-field-${field.key}`
          return (
            <Form.Item
              key={field.key}
              htmlFor={id}
              label={field.label || field.key}
              required={field.required && canEdit(field)}
              validateStatus={issue ? 'error' : undefined}
              help={issue ? t(`workflow.form.runtime.${issue.code}`) : undefined}
            >
              {control(field, id)}
            </Form.Item>
          )
        })}
      </Form>
      <Modal
        open={previewState !== null}
        title={previewState?.title}
        footer={null}
        width="min(880px, calc(100vw - 32px))"
        onCancel={closePreview}
        destroyOnHidden
      >
        {previewState?.kind === 'image' ? (
          <img
            src={previewState.url}
            alt={previewState.title}
            style={{ display: 'block', maxWidth: '100%', maxHeight: '72vh', margin: '0 auto', objectFit: 'contain' }}
            onError={() => {
              const id = previewState.id
              closePreview()
              const text = t('workflow.form.attachmentFailed')
              setAttachmentError(id, text)
              message.error(text)
            }}
          />
        ) : previewState?.kind === 'pdf' ? (
          <iframe
            src={previewState.url}
            title={previewState.title}
            style={{ width: '100%', height: '72vh', border: 0 }}
          />
        ) : null}
      </Modal>
    </>
  )
})

/** 只有能被 dayjs 解析的字符串才给 DatePicker;脏数据回显成空而不是 Invalid Date。 */
function parseDate(raw: string | undefined): dayjs.Dayjs | null {
  if (!raw) return null
  const parsed = dayjs(raw)
  return parsed.isValid() ? parsed : null
}

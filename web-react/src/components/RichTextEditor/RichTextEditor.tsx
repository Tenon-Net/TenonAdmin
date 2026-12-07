import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { App, Button, Input, Popover, Spin, Tooltip } from 'antd'
import { EditorContent, useEditor, useEditorState } from '@tiptap/react'
import StarterKit from '@tiptap/starter-kit'
import Image from '@tiptap/extension-image'
import { CharacterCount, type CharacterCountOptions, Placeholder } from '@tiptap/extensions'
import { EditorState, Plugin } from '@tiptap/pm/state'
import { useTranslation } from 'react-i18next'
import { fileApi } from '@/api'
import { AppIcon } from '@/components/AppIcon'
import { DEFAULT_IMAGE_ACCEPT, validateImageFile } from '@/components/ImageUpload/imageUploadModel'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import type { FileUploadOutput } from '@/types/api'
import { translateError } from '@/utils/error'
import { isSafeImageUrl, isSafeLinkUrl, normalizeRichHtml, sanitizeRichHtml } from './sanitizeHtml'
import './rich-text.css'

const SafeImage = Image.extend({
  parseHTML() {
    return [
      {
        tag: 'img[src]',
        getAttrs: (node) => {
          const src = typeof node === 'string' ? null : node.getAttribute('src')
          return isSafeImageUrl(src) ? {} : false
        },
      },
    ]
  },
  addInputRules() {
    return []
  },
})

const EXTERNAL_SYNC_META = 'tenonExternalSync'

function normalizeMaxLength(limit: number | undefined): number | null {
  return typeof limit === 'number' && Number.isFinite(limit) && limit > 0 ? Math.floor(limit) : null
}

const ControlledCharacterCount = CharacterCount.extend<
  CharacterCountOptions & { getLimit?: () => number | null }
>({
  addOptions() {
    return {
      ...this.parent?.(),
      limit: null,
      autoTrim: false,
      getLimit: undefined,
    } as CharacterCountOptions & { getLimit?: () => number | null }
  },
  addProseMirrorPlugins() {
    const plugins = this.parent?.() ?? []
    return plugins.map((plugin) => {
      const baseFilter = plugin.spec.filterTransaction
      if (!baseFilter) return plugin
      return new Plugin({
        ...plugin.spec,
        filterTransaction: (transaction, state) => {
          if (transaction.getMeta(EXTERNAL_SYNC_META)) return true
          if (typeof this.options.getLimit === 'function') {
            this.options.limit = this.options.getLimit()
          }
          return baseFilter(transaction, state)
        },
      })
    })
  },
})

export interface RichTextEditorProps {
  value?: string | null
  onChange?: (value: string) => void
  placeholder?: string
  disabled?: boolean
  readOnly?: boolean
  minHeight?: number
  maxHeight?: number
  maxLength?: number
  maxImageSizeMb?: number
  uploadImage?: (file: File) => Promise<string>
  onImageUploaded?: (out: FileUploadOutput) => void
}

/** 基于 TipTap 3 的所见即所得富文本编辑器，支持安全链接弹窗、签名直链图片上传与字符上限统计。 */
export function RichTextEditor({
  value = '',
  onChange,
  placeholder,
  disabled = false,
  readOnly = false,
  minHeight = 220,
  maxHeight,
  maxLength,
  maxImageSizeMb = 5,
  uploadImage,
  onImageUploaded,
}: RichTextEditorProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const pageActive = useCachedPageActive()
  const imageInputRef = useRef<HTMLInputElement | null>(null)
  const isLocked = Boolean(disabled || readOnly)
  const effectiveMaxLength = normalizeMaxLength(maxLength)
  const maxLengthRef = useRef(effectiveMaxLength)
  maxLengthRef.current = effectiveMaxLength

  const [initialContent] = useState(() => sanitizeRichHtml(value))
  const [pendingUploads, setPendingUploads] = useState(0)
  const uploadingImage = pendingUploads > 0
  const [linkPopoverOpen, setLinkPopoverOpen] = useState(false)
  const [linkUrl, setLinkUrl] = useState('')

  const tRef = useRef(t)
  tRef.current = t
  const valueRef = useRef(value)
  valueRef.current = value
  const onChangeRef = useRef(onChange)
  onChangeRef.current = onChange
  const placeholderRef = useRef(placeholder)
  placeholderRef.current = placeholder
  const lockedRef = useRef(isLocked)
  lockedRef.current = isLocked
  const uploadImageRef = useRef(uploadImage)
  uploadImageRef.current = uploadImage
  const onImageUploadedRef = useRef(onImageUploaded)
  onImageUploadedRef.current = onImageUploaded
  const lastEmittedHtmlRef = useRef<string | null>(null)
  const contentGenRef = useRef(0)

  const performUploadImage = useCallback(
    async (file: File, expectedGen: number): Promise<string | null> => {
      const errKey = validateImageFile(file, { maxSizeMb: maxImageSizeMb, accept: DEFAULT_IMAGE_ACCEPT })
      if (errKey === 'invalidType') {
        message.error(tRef.current('imageUpload.invalidType'))
        return null
      }
      if (errKey === 'tooLarge') {
        message.error(tRef.current('imageUpload.tooLarge', { max: maxImageSizeMb }))
        return null
      }
      setPendingUploads((n) => n + 1)
      try {
        if (uploadImageRef.current) {
          return (await uploadImageRef.current(file)) || null
        }
        const out = await fileApi.upload(file)
        if (
          expectedGen === contentGenRef.current &&
          !lockedRef.current &&
          editorRef.current &&
          !editorRef.current.isDestroyed
        ) {
          onImageUploadedRef.current?.(out)
        }
        return out.viewUrl ?? null
      } catch (err) {
        if (expectedGen === contentGenRef.current && editorRef.current && !editorRef.current.isDestroyed) {
          message.error(translateError(err))
        }
        return null
      } finally {
        setPendingUploads((n) => Math.max(0, n - 1))
      }
    },
    [maxImageSizeMb, message],
  )

  const editorRef = useRef<ReturnType<typeof useEditor> | null>(null)

  const insertUploadedImage = useCallback(
    async (file: File) => {
      const startGen = contentGenRef.current
      const url = await performUploadImage(file, startGen)
      const inst = editorRef.current
      if (startGen !== contentGenRef.current || !url || !isSafeImageUrl(url) || !inst || inst.isDestroyed || lockedRef.current) return
      inst.chain().focus().setImage({ src: url }).run()
    },
    [performUploadImage],
  )

  const extensions = useMemo(
    () => [
      StarterKit.configure({
        link: {
          openOnClick: false,
          autolink: true,
          defaultProtocol: 'https',
          HTMLAttributes: { target: '_blank', rel: 'noopener noreferrer' },
          isAllowedUri: (url) => isSafeLinkUrl(url),
        },
      }),
      SafeImage.configure({
        inline: false,
        allowBase64: false,
      }),
      Placeholder.configure({
        placeholder: () => placeholderRef.current ?? tRef.current('richText.placeholder'),
      }),
      ControlledCharacterCount.configure({
        autoTrim: false,
        getLimit: () => maxLengthRef.current,
      }),
    ],
    [],
  )

  const editorProps = useMemo(
    () => ({
      transformPastedHTML: (html: string) => sanitizeRichHtml(html),
      handlePaste: (_view: unknown, event: ClipboardEvent) => {
        if (lockedRef.current) return false
        const files = Array.from(event.clipboardData?.files ?? []).filter((f) => f.type.startsWith('image/'))
        if (files.length === 0) return false
        event.preventDefault()
        for (const file of files) {
          void insertUploadedImage(file)
        }
        return true
      },
      handleDrop: (_view: unknown, event: DragEvent) => {
        if (lockedRef.current) return false
        const files = Array.from(event.dataTransfer?.files ?? []).filter((f) => f.type.startsWith('image/'))
        if (files.length === 0) return false
        event.preventDefault()
        for (const file of files) {
          void insertUploadedImage(file)
        }
        return true
      },
    }),
    [insertUploadedImage],
  )

  const editor = useEditor({
    content: initialContent,
    editable: !isLocked,
    extensions,
    editorProps,
    onUpdate: ({ editor: inst }) => {
      const normalized = normalizeRichHtml(inst.getHTML())
      if (normalizeRichHtml(valueRef.current) !== normalized) {
        lastEmittedHtmlRef.current = normalized
        onChangeRef.current?.(normalized)
      }
    },
  })
  editorRef.current = editor

  useEffect(() => {
    if (!editor || editor.isDestroyed) return
    if (lastEmittedHtmlRef.current !== null && value === lastEmittedHtmlRef.current) {
      lastEmittedHtmlRef.current = null
      return
    }
    lastEmittedHtmlRef.current = null
    const nextNormalized = normalizeRichHtml(value)
    const currentNormalized = normalizeRichHtml(editor.getHTML())
    if (nextNormalized !== currentNormalized) {
      contentGenRef.current += 1
      editor
        .chain()
        .setMeta(EXTERNAL_SYNC_META, true)
        .setMeta('addToHistory', false)
        .setContent(nextNormalized, { emitUpdate: false })
        .run()
      if (!editor.isDestroyed && editor.view) {
        // 重置撤销/重做栈，避免外部切换记录或重置表单后按 Undo 恢复上一条记录
        const nextState = EditorState.create({
          doc: editor.state.doc,
          plugins: editor.state.plugins,
        })
        editor.view.updateState(nextState)
        editor.view.dispatch(editor.state.tr.setMeta('addToHistory', false).setMeta('preventUpdate', true))
      }
    }
  }, [editor, value])

  useEffect(() => {
    if (isLocked) setLinkPopoverOpen(false)
    if (!editor || editor.isDestroyed) return
    editor.setEditable(!isLocked, false)
  }, [editor, isLocked])

  useEffect(() => {
    if (!pageActive) setLinkPopoverOpen(false)
  }, [pageActive])

  const editorState = useEditorState({
    editor,
    selector: ({ editor: inst }) => ({
      canUndo: inst?.can().undo() ?? false,
      canRedo: inst?.can().redo() ?? false,
      h1: inst?.isActive('heading', { level: 1 }) ?? false,
      h2: inst?.isActive('heading', { level: 2 }) ?? false,
      h3: inst?.isActive('heading', { level: 3 }) ?? false,
      bold: inst?.isActive('bold') ?? false,
      italic: inst?.isActive('italic') ?? false,
      underline: inst?.isActive('underline') ?? false,
      strike: inst?.isActive('strike') ?? false,
      code: inst?.isActive('code') ?? false,
      bulletList: inst?.isActive('bulletList') ?? false,
      orderedList: inst?.isActive('orderedList') ?? false,
      blockquote: inst?.isActive('blockquote') ?? false,
      codeBlock: inst?.isActive('codeBlock') ?? false,
      link: inst?.isActive('link') ?? false,
      charCount: inst?.storage.characterCount?.characters() ?? 0,
    }),
  })

  const toolbarGroups = useMemo(
    () => [
      [
        {
          key: 'undo',
          icon: 'ph:arrow-u-up-left',
          label: t('richText.undo'),
          isToggle: false,
          active: false,
          disabled: !editorState?.canUndo,
          run: () => editor?.chain().focus().undo().run(),
        },
        {
          key: 'redo',
          icon: 'ph:arrow-u-up-right',
          label: t('richText.redo'),
          isToggle: false,
          active: false,
          disabled: !editorState?.canRedo,
          run: () => editor?.chain().focus().redo().run(),
        },
      ],
      [
        {
          key: 'h1',
          icon: 'ph:text-h-one',
          label: t('richText.h1'),
          isToggle: true,
          active: !!editorState?.h1,
          disabled: false,
          run: () => editor?.chain().focus().toggleHeading({ level: 1 }).run(),
        },
        {
          key: 'h2',
          icon: 'ph:text-h-two',
          label: t('richText.h2'),
          isToggle: true,
          active: !!editorState?.h2,
          disabled: false,
          run: () => editor?.chain().focus().toggleHeading({ level: 2 }).run(),
        },
        {
          key: 'h3',
          icon: 'ph:text-h-three',
          label: t('richText.h3'),
          isToggle: true,
          active: !!editorState?.h3,
          disabled: false,
          run: () => editor?.chain().focus().toggleHeading({ level: 3 }).run(),
        },
      ],
      [
        {
          key: 'bold',
          icon: 'ph:text-b',
          label: t('richText.bold'),
          isToggle: true,
          active: !!editorState?.bold,
          disabled: false,
          run: () => editor?.chain().focus().toggleBold().run(),
        },
        {
          key: 'italic',
          icon: 'ph:text-italic',
          label: t('richText.italic'),
          isToggle: true,
          active: !!editorState?.italic,
          disabled: false,
          run: () => editor?.chain().focus().toggleItalic().run(),
        },
        {
          key: 'underline',
          icon: 'ph:text-underline',
          label: t('richText.underline'),
          isToggle: true,
          active: !!editorState?.underline,
          disabled: false,
          run: () => editor?.chain().focus().toggleUnderline().run(),
        },
        {
          key: 'strike',
          icon: 'ph:text-strikethrough',
          label: t('richText.strike'),
          isToggle: true,
          active: !!editorState?.strike,
          disabled: false,
          run: () => editor?.chain().focus().toggleStrike().run(),
        },
        {
          key: 'code',
          icon: 'ph:code',
          label: t('richText.inlineCode'),
          isToggle: true,
          active: !!editorState?.code,
          disabled: false,
          run: () => editor?.chain().focus().toggleCode().run(),
        },
      ],
      [
        {
          key: 'bulletList',
          icon: 'ph:list-bullets',
          label: t('richText.bulletList'),
          isToggle: true,
          active: !!editorState?.bulletList,
          disabled: false,
          run: () => editor?.chain().focus().toggleBulletList().run(),
        },
        {
          key: 'orderedList',
          icon: 'ph:list-numbers',
          label: t('richText.orderedList'),
          isToggle: true,
          active: !!editorState?.orderedList,
          disabled: false,
          run: () => editor?.chain().focus().toggleOrderedList().run(),
        },
        {
          key: 'blockquote',
          icon: 'ph:quotes',
          label: t('richText.blockquote'),
          isToggle: true,
          active: !!editorState?.blockquote,
          disabled: false,
          run: () => editor?.chain().focus().toggleBlockquote().run(),
        },
        {
          key: 'codeBlock',
          icon: 'ph:code-block',
          label: t('richText.codeBlock'),
          isToggle: true,
          active: !!editorState?.codeBlock,
          disabled: false,
          run: () => editor?.chain().focus().toggleCodeBlock().run(),
        },
        {
          key: 'hr',
          icon: 'ph:minus',
          label: t('richText.horizontalRule'),
          isToggle: false,
          active: false,
          disabled: false,
          run: () => editor?.chain().focus().setHorizontalRule().run(),
        },
      ],
    ],
    [editor, editorState, t],
  )

  const applyLink = () => {
    if (!editor || isLocked) return
    const trimmed = linkUrl.trim()
    if (!trimmed) {
      editor.chain().focus().unsetLink().run()
      setLinkPopoverOpen(false)
      return
    }
    if (!isSafeLinkUrl(trimmed)) {
      message.error(t('richText.linkInvalid'))
      return
    }
    if (editor.state.selection.empty && !editor.isActive('link')) {
      editor
        .chain()
        .focus()
        .insertContent({ type: 'text', text: trimmed, marks: [{ type: 'link', attrs: { href: trimmed } }] })
        .run()
    } else {
      editor.chain().focus().extendMarkRange('link').setLink({ href: trimmed }).run()
    }
    setLinkPopoverOpen(false)
  }

  const removeLink = () => {
    if (isLocked) return
    editor?.chain().focus().unsetLink().run()
    setLinkUrl('')
    setLinkPopoverOpen(false)
  }

  const charCount = editorState?.charCount ?? 0

  return (
    <div className={`tenon-rte${disabled ? ' is-disabled' : ''}${readOnly ? ' is-readonly' : ''}`}>
      <input
        ref={imageInputRef}
        type="file"
        className="tenon-rte__sr-input"
        tabIndex={-1}
        aria-hidden="true"
        accept={DEFAULT_IMAGE_ACCEPT}
        disabled={isLocked || uploadingImage}
        onChange={async (e) => {
          const file = e.target.files?.[0]
          e.target.value = ''
          if (file) await insertUploadedImage(file)
        }}
      />

      {!readOnly && (
        <div className="tenon-rte__toolbar" role="toolbar" aria-label={t('richText.toolbar')}>
          {toolbarGroups.map((group, gIdx) => (
            <Fragment key={gIdx}>
              {gIdx > 0 && <span className="tenon-rte__divider" />}
              {group.map((item) => (
                <Tooltip key={item.key} title={item.label}>
                  <button
                    type="button"
                    className={`tenon-rte__btn${item.active ? ' is-active' : ''}`}
                    disabled={disabled || item.disabled}
                    aria-pressed={item.isToggle ? item.active : undefined}
                    aria-label={item.label}
                    onClick={item.run}
                  >
                    <AppIcon icon={item.icon} size={16} />
                  </button>
                </Tooltip>
              ))}
            </Fragment>
          ))}

          <span className="tenon-rte__divider" />

          <Popover
            trigger="click"
            placement="bottom"
            destroyOnHidden
            open={linkPopoverOpen}
            onOpenChange={(next) => {
              if (next && isLocked) return
              setLinkPopoverOpen(next)
              if (next && editor) {
                setLinkUrl((editor.getAttributes('link').href as string | undefined) ?? '')
              }
            }}
            content={
              <div className="tenon-rte__link-popover" data-testid="link-popover">
                <Input
                  size="small"
                  value={linkUrl}
                  placeholder={t('richText.linkUrlPlaceholder')}
                  onChange={(e) => setLinkUrl(e.target.value)}
                  onPressEnter={(e) => {
                    e.preventDefault()
                    applyLink()
                  }}
                />
                <div className="tenon-rte__link-actions">
                  {editorState?.link && (
                    <Button
                      size="small"
                      type="text"
                      icon={<AppIcon icon="ph:link-break" size={13} />}
                      onClick={removeLink}
                    >
                      {t('richText.unlink')}
                    </Button>
                  )}
                  <Button
                    size="small"
                    type="primary"
                    icon={<AppIcon icon="ph:check" size={13} />}
                    onClick={applyLink}
                  >
                    {t('common.confirm')}
                  </Button>
                </div>
              </div>
            }
          >
            <button
              type="button"
              className={`tenon-rte__btn${editorState?.link ? ' is-active' : ''}`}
              disabled={disabled}
              aria-pressed={!!editorState?.link}
              title={t('richText.link')}
              aria-label={t('richText.link')}
            >
              <AppIcon icon="ph:link" size={16} />
            </button>
          </Popover>

          <Tooltip title={uploadingImage ? t('richText.imageUploading') : t('richText.image')}>
            <button
              type="button"
              className="tenon-rte__btn"
              disabled={disabled || uploadingImage}
              aria-label={t('richText.image')}
              onClick={() => {
                if (!isLocked && !uploadingImage) imageInputRef.current?.click()
              }}
            >
              {uploadingImage ? <Spin size="small" /> : <AppIcon icon="ph:image" size={16} />}
            </button>
          </Tooltip>

          <Tooltip title={t('richText.clearFormat')}>
            <button
              type="button"
              className="tenon-rte__btn"
              disabled={disabled}
              aria-label={t('richText.clearFormat')}
              onClick={() => {
                if (!isLocked) editor?.chain().focus().unsetAllMarks().clearNodes().run()
              }}
            >
              <AppIcon icon="ph:eraser" size={16} />
            </button>
          </Tooltip>
        </div>
      )}

      <EditorContent
        editor={editor}
        className="tenon-rte__content"
        style={{
          minHeight,
          ...(maxHeight ? { maxHeight, overflowY: 'auto' } : {}),
        }}
      />

      {effectiveMaxLength !== null && (
        <div className="tenon-rte__footer">
          <span className={`tenon-rte__counter${charCount >= effectiveMaxLength ? ' is-limit' : ''}`}>
            {t('richText.charCount', { current: charCount, max: effectiveMaxLength })}
          </span>
        </div>
      )}
    </div>
  )
}

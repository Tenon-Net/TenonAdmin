<script setup lang="ts">
// RichTextEditor: 基于 TipTap 3 的所见即所得富文本编辑器，支持安全链接弹窗、签名直链图片上传与字符上限统计。
import { computed, onDeactivated, shallowRef, useTemplateRef, watch } from 'vue'
import { NButton, NInput, NPopover, NSpin, NTooltip, useMessage } from 'naive-ui'
import { useEditor, EditorContent } from '@tiptap/vue-3'
import StarterKit from '@tiptap/starter-kit'
import Image from '@tiptap/extension-image'
import { CharacterCount, type CharacterCountOptions, Placeholder } from '@tiptap/extensions'
import { EditorState, Plugin } from '@tiptap/pm/state'
import { useI18n } from 'vue-i18n'
import { fileApi } from '@/api'
import AppIcon from '@/components/AppIcon.vue'
import type { FileUploadOutput } from '@/types/api'
import { translateError } from '@/utils/error'
import { DEFAULT_IMAGE_ACCEPT, validateImageFile } from '@/components/ImageUpload/imageUploadModel'
import { isSafeImageUrl, isSafeLinkUrl, normalizeRichHtml, sanitizeRichHtml } from './sanitizeHtml'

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

const value = defineModel<string | null>('value', { default: '' })

const {
  placeholder,
  disabled = false,
  readonly = false,
  minHeight = 220,
  maxHeight,
  maxLength,
  maxImageSizeMb = 5,
  uploadImage,
} = defineProps<{
  placeholder?: string
  disabled?: boolean
  readonly?: boolean
  minHeight?: number
  maxHeight?: number
  maxLength?: number
  maxImageSizeMb?: number
  uploadImage?: (file: File) => Promise<string>
}>()

const emit = defineEmits<{
  imageUploaded: [out: FileUploadOutput]
}>()

const { t } = useI18n()
const message = useMessage()
const imageInput = useTemplateRef<HTMLInputElement>('imageInput')

const pendingUploads = shallowRef(0)
const uploadingImage = computed(() => pendingUploads.value > 0)
const linkPopoverOpen = shallowRef(false)
const linkUrl = shallowRef('')
const isReadOnly = computed(() => !!(disabled || readonly))
const effectiveMaxLength = computed(() => normalizeMaxLength(maxLength))
let lastEmittedHtml: string | null = null
let contentGeneration = 0

async function performUploadImage(file: File, expectedGen: number): Promise<string | null> {
  const errKey = validateImageFile(file, { maxSizeMb: maxImageSizeMb, accept: DEFAULT_IMAGE_ACCEPT })
  if (errKey === 'invalidType') {
    message.error(t('imageUpload.invalidType'))
    return null
  }
  if (errKey === 'tooLarge') {
    message.error(t('imageUpload.tooLarge', { max: maxImageSizeMb }))
    return null
  }
  pendingUploads.value += 1
  try {
    if (uploadImage) {
      return (await uploadImage(file)) || null
    }
    const out = await fileApi.upload(file)
    if (expectedGen === contentGeneration && !isReadOnly.value && editor.value && !editor.value.isDestroyed) {
      emit('imageUploaded', out)
    }
    return out.viewUrl ?? null
  } catch (err) {
    if (expectedGen === contentGeneration && editor.value && !editor.value.isDestroyed) {
      message.error(translateError(err))
    }
    return null
  } finally {
    pendingUploads.value = Math.max(0, pendingUploads.value - 1)
  }
}

async function insertUploadedImage(file: File) {
  const startGen = contentGeneration
  const url = await performUploadImage(file, startGen)
  const inst = editor.value
  if (startGen !== contentGeneration || !url || !isSafeImageUrl(url) || !inst || inst.isDestroyed || isReadOnly.value) return
  inst.chain().focus().setImage({ src: url }).run()
}

const editor = useEditor({
  content: sanitizeRichHtml(value.value),
  editable: !isReadOnly.value,
  extensions: [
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
      placeholder: () => placeholder ?? t('richText.placeholder'),
    }),
    ControlledCharacterCount.configure({
      autoTrim: false,
      getLimit: () => effectiveMaxLength.value,
    }),
  ],
  editorProps: {
    transformPastedHTML: (html) => sanitizeRichHtml(html),
    handlePaste: (_view, event) => {
      if (isReadOnly.value) return false
      const files = Array.from(event.clipboardData?.files ?? []).filter((f) => f.type.startsWith('image/'))
      if (files.length === 0) return false
      event.preventDefault()
      for (const file of files) {
        void insertUploadedImage(file)
      }
      return true
    },
    handleDrop: (_view, event) => {
      if (isReadOnly.value) return false
      const files = Array.from(event.dataTransfer?.files ?? []).filter((f) => f.type.startsWith('image/'))
      if (files.length === 0) return false
      event.preventDefault()
      for (const file of files) {
        void insertUploadedImage(file)
      }
      return true
    },
  },
  onUpdate: ({ editor: inst }) => {
    const normalized = normalizeRichHtml(inst.getHTML())
    if (normalizeRichHtml(value.value) !== normalized) {
      lastEmittedHtml = normalized
      value.value = normalized
    }
  },
})

watch(
  [editor, () => value.value] as const,
  ([inst, next]) => {
    if (!inst || inst.isDestroyed) return
    if (lastEmittedHtml !== null && next === lastEmittedHtml) {
      lastEmittedHtml = null
      return
    }
    lastEmittedHtml = null
    const nextNormalized = normalizeRichHtml(next)
    const currentNormalized = normalizeRichHtml(inst.getHTML())
    if (nextNormalized !== currentNormalized) {
      contentGeneration += 1
      inst
        .chain()
        .setMeta(EXTERNAL_SYNC_META, true)
        .setMeta('addToHistory', false)
        .setContent(nextNormalized, { emitUpdate: false })
        .run()
      if (!inst.isDestroyed && inst.view) {
        // 重置撤销/重做栈，避免外部切换记录或重置表单后按 Undo 恢复上一条记录
        const nextState = EditorState.create({
          doc: inst.state.doc,
          plugins: inst.state.plugins,
        })
        inst.view.updateState(nextState)
        inst.view.dispatch(inst.state.tr.setMeta('addToHistory', false).setMeta('preventUpdate', true))
      }
    }
  },
)

watch(
  [editor, isReadOnly] as const,
  ([inst, locked]) => {
    if (locked) linkPopoverOpen.value = false
    if (!inst || inst.isDestroyed) return
    inst.setEditable(!locked, false)
  },
  { immediate: true },
)

onDeactivated(() => {
  linkPopoverOpen.value = false
})

interface ToolbarAction {
  key: string
  icon: string
  labelKey: string
  active?: () => boolean
  disabled?: () => boolean
  run: () => void
}

const historyActions: ToolbarAction[] = [
  {
    key: 'undo',
    icon: 'ph:arrow-u-up-left',
    labelKey: 'richText.undo',
    disabled: () => !editor.value?.can().undo(),
    run: () => editor.value?.chain().focus().undo().run(),
  },
  {
    key: 'redo',
    icon: 'ph:arrow-u-up-right',
    labelKey: 'richText.redo',
    disabled: () => !editor.value?.can().redo(),
    run: () => editor.value?.chain().focus().redo().run(),
  },
]

const headingActions: ToolbarAction[] = [1, 2, 3].map((level) => ({
  key: `h${level}`,
  icon: level === 1 ? 'ph:text-h-one' : level === 2 ? 'ph:text-h-two' : 'ph:text-h-three',
  labelKey: `richText.h${level}`,
  active: () => !!editor.value?.isActive('heading', { level }),
  run: () => editor.value?.chain().focus().toggleHeading({ level: level as 1 | 2 | 3 }).run(),
}))

const inlineActions: ToolbarAction[] = [
  {
    key: 'bold',
    icon: 'ph:text-b',
    labelKey: 'richText.bold',
    active: () => !!editor.value?.isActive('bold'),
    run: () => editor.value?.chain().focus().toggleBold().run(),
  },
  {
    key: 'italic',
    icon: 'ph:text-italic',
    labelKey: 'richText.italic',
    active: () => !!editor.value?.isActive('italic'),
    run: () => editor.value?.chain().focus().toggleItalic().run(),
  },
  {
    key: 'underline',
    icon: 'ph:text-underline',
    labelKey: 'richText.underline',
    active: () => !!editor.value?.isActive('underline'),
    run: () => editor.value?.chain().focus().toggleUnderline().run(),
  },
  {
    key: 'strike',
    icon: 'ph:text-strikethrough',
    labelKey: 'richText.strike',
    active: () => !!editor.value?.isActive('strike'),
    run: () => editor.value?.chain().focus().toggleStrike().run(),
  },
  {
    key: 'code',
    icon: 'ph:code',
    labelKey: 'richText.inlineCode',
    active: () => !!editor.value?.isActive('code'),
    run: () => editor.value?.chain().focus().toggleCode().run(),
  },
]

const blockActions: ToolbarAction[] = [
  {
    key: 'bulletList',
    icon: 'ph:list-bullets',
    labelKey: 'richText.bulletList',
    active: () => !!editor.value?.isActive('bulletList'),
    run: () => editor.value?.chain().focus().toggleBulletList().run(),
  },
  {
    key: 'orderedList',
    icon: 'ph:list-numbers',
    labelKey: 'richText.orderedList',
    active: () => !!editor.value?.isActive('orderedList'),
    run: () => editor.value?.chain().focus().toggleOrderedList().run(),
  },
  {
    key: 'blockquote',
    icon: 'ph:quotes',
    labelKey: 'richText.blockquote',
    active: () => !!editor.value?.isActive('blockquote'),
    run: () => editor.value?.chain().focus().toggleBlockquote().run(),
  },
  {
    key: 'codeBlock',
    icon: 'ph:code-block',
    labelKey: 'richText.codeBlock',
    active: () => !!editor.value?.isActive('codeBlock'),
    run: () => editor.value?.chain().focus().toggleCodeBlock().run(),
  },
  {
    key: 'hr',
    icon: 'ph:minus',
    labelKey: 'richText.horizontalRule',
    run: () => editor.value?.chain().focus().setHorizontalRule().run(),
  },
]

const toolbarGroups = [historyActions, headingActions, inlineActions, blockActions]

const charCount = computed(() => editor.value?.storage.characterCount?.characters() ?? 0)
const isLinkActive = computed(() => !!editor.value?.isActive('link'))

const contentStyle = computed(() => ({
  minHeight: `${minHeight}px`,
  ...(maxHeight ? { maxHeight: `${maxHeight}px`, overflowY: 'auto' as const } : {}),
}))

function onOpenLinkPopover(next: boolean) {
  linkPopoverOpen.value = next
  if (next && editor.value) {
    linkUrl.value = (editor.value.getAttributes('link').href as string | undefined) ?? ''
  }
}

function applyLink() {
  const inst = editor.value
  if (!inst || isReadOnly.value) return
  const trimmed = linkUrl.value.trim()
  if (!trimmed) {
    inst.chain().focus().unsetLink().run()
    linkPopoverOpen.value = false
    return
  }
  if (!isSafeLinkUrl(trimmed)) {
    message.error(t('richText.linkInvalid'))
    return
  }
  if (inst.state.selection.empty && !inst.isActive('link')) {
    inst
      .chain()
      .focus()
      .insertContent({ type: 'text', text: trimmed, marks: [{ type: 'link', attrs: { href: trimmed } }] })
      .run()
  } else {
    inst.chain().focus().extendMarkRange('link').setLink({ href: trimmed }).run()
  }
  linkPopoverOpen.value = false
}

function removeLink() {
  if (isReadOnly.value) return
  editor.value?.chain().focus().unsetLink().run()
  linkUrl.value = ''
  linkPopoverOpen.value = false
}

function triggerImagePicker() {
  if (isReadOnly.value || uploadingImage.value) return
  imageInput.value?.click()
}

async function onImageSelected(event: Event) {
  const input = event.target as HTMLInputElement | null
  const file = input?.files?.[0]
  if (input) input.value = ''
  if (!file) return
  await insertUploadedImage(file)
}

function clearFormatting() {
  if (isReadOnly.value) return
  editor.value?.chain().focus().unsetAllMarks().clearNodes().run()
}
</script>

<template>
  <div class="tenon-rte" :class="{ 'is-disabled': disabled, 'is-readonly': readonly }">
    <input
      ref="imageInput"
      type="file"
      class="sr-input"
      tabindex="-1"
      aria-hidden="true"
      accept="image/png,image/jpeg,image/webp,image/gif"
      :disabled="isReadOnly || uploadingImage"
      @change="onImageSelected"
    >

    <div v-if="!readonly" class="rte-toolbar" role="toolbar" :aria-label="t('richText.toolbar')">
      <template v-for="(group, gIdx) in toolbarGroups" :key="gIdx">
        <span v-if="gIdx > 0" class="toolbar-divider" />
        <n-tooltip v-for="item in group" :key="item.key" trigger="hover">
          <template #trigger>
            <button
              type="button"
              class="toolbar-btn"
              :class="{ 'is-active': item.active?.() }"
              :disabled="disabled || item.disabled?.()"
              :aria-pressed="item.active ? item.active() : undefined"
              :aria-label="t(item.labelKey)"
              @click="item.run()"
            >
              <AppIcon :icon="item.icon" :size="16" />
            </button>
          </template>
          {{ t(item.labelKey) }}
        </n-tooltip>
      </template>

      <span class="toolbar-divider" />

      <!-- 链接 -->
      <n-popover
        trigger="click"
        placement="bottom"
        :show="linkPopoverOpen"
        @update:show="onOpenLinkPopover"
      >
        <template #trigger>
          <button
            type="button"
            class="toolbar-btn"
            :class="{ 'is-active': isLinkActive }"
            :disabled="disabled"
            :aria-pressed="isLinkActive"
            :title="t('richText.link')"
            :aria-label="t('richText.link')"
          >
            <AppIcon icon="ph:link" :size="16" />
          </button>
        </template>
        <div class="link-popover">
          <n-input
            v-model:value="linkUrl"
            size="small"
            :placeholder="t('richText.linkUrlPlaceholder')"
            @keydown.enter.prevent="applyLink"
          />
          <div class="link-popover-actions">
            <n-button v-if="isLinkActive" size="tiny" quaternary @click="removeLink">
              <template #icon><AppIcon icon="ph:link-break" :size="13" /></template>
              {{ t('richText.unlink') }}
            </n-button>
            <n-button size="tiny" type="primary" @click="applyLink">
              <template #icon><AppIcon icon="ph:check" :size="13" /></template>
              {{ t('common.confirm') }}
            </n-button>
          </div>
        </div>
      </n-popover>

      <!-- 上传图片 -->
      <n-tooltip trigger="hover">
        <template #trigger>
          <button
            type="button"
            class="toolbar-btn"
            :disabled="disabled || uploadingImage"
            :aria-label="t('richText.image')"
            @click="triggerImagePicker"
          >
            <n-spin v-if="uploadingImage" :size="14" />
            <AppIcon v-else icon="ph:image" :size="16" />
          </button>
        </template>
        {{ uploadingImage ? t('richText.imageUploading') : t('richText.image') }}
      </n-tooltip>

      <!-- 清除格式 -->
      <n-tooltip trigger="hover">
        <template #trigger>
          <button
            type="button"
            class="toolbar-btn"
            :disabled="disabled"
            :aria-label="t('richText.clearFormat')"
            @click="clearFormatting"
          >
            <AppIcon icon="ph:eraser" :size="16" />
          </button>
        </template>
        {{ t('richText.clearFormat') }}
      </n-tooltip>
    </div>

    <EditorContent :editor="editor" class="rte-content" :style="contentStyle" />

    <div v-if="effectiveMaxLength !== null" class="rte-footer">
      <span class="rte-counter" :class="{ 'is-limit': charCount >= effectiveMaxLength }">
        {{ t('richText.charCount', { current: charCount, max: effectiveMaxLength }) }}
      </span>
    </div>
  </div>
</template>

<style scoped>
.tenon-rte {
  border: 1px solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-bg-container);
  color: var(--color-text-primary);
  overflow: hidden;
  transition: border-color var(--motion-duration-feedback) var(--motion-ease-standard);
}

.tenon-rte:focus-within:not(.is-disabled) {
  border-color: var(--color-primary);
}

.tenon-rte.is-disabled {
  opacity: 0.72;
  background: var(--color-fill);
}

.sr-input {
  position: absolute;
  width: 1px;
  height: 1px;
  padding: 0;
  margin: -1px;
  overflow: hidden;
  clip-path: inset(50%);
  border: 0;
}

.rte-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 2px;
  padding: 6px 8px;
  border-bottom: 1px solid var(--color-border);
  background: var(--color-fill);
}

.toolbar-divider {
  width: 1px;
  height: 16px;
  margin: 0 4px;
  background: var(--color-border-strong);
}

.toolbar-btn {
  width: 28px;
  height: 28px;
  border: none;
  border-radius: var(--radius-sm);
  background: transparent;
  color: var(--color-text-secondary);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
}

.toolbar-btn:hover:not(:disabled) {
  background: var(--color-fill-hover);
  color: var(--color-text-primary);
}

.toolbar-btn.is-active {
  background: var(--color-primary-light);
  color: var(--color-primary);
}

:global(:root[data-theme='dark']) .toolbar-btn.is-active {
  color: var(--color-primary-hover);
  box-shadow: inset 0 0 0 1px var(--color-primary);
}

.toolbar-btn:disabled {
  cursor: not-allowed;
  opacity: 0.45;
}

.link-popover {
  display: flex;
  flex-direction: column;
  gap: var(--space-8);
  width: 250px;
}

.link-popover-actions {
  display: flex;
  justify-content: flex-end;
  gap: var(--space-4);
}

.rte-content :deep(.tiptap) {
  min-height: inherit;
  padding: 12px 14px;
  outline: none;
  font-size: var(--font-size-base);
  line-height: 1.7;
}

.rte-content :deep(.tiptap p.is-editor-empty:first-child::before) {
  content: attr(data-placeholder);
  float: left;
  color: var(--color-text-tertiary);
  pointer-events: none;
  height: 0;
}

.rte-content :deep(.tiptap h1),
.rte-content :deep(.tiptap h2),
.rte-content :deep(.tiptap h3) {
  margin: 0.8em 0 0.4em;
  font-weight: var(--font-weight-semibold);
  line-height: 1.35;
}

.rte-content :deep(.tiptap h1) { font-size: 1.5em; }
.rte-content :deep(.tiptap h2) { font-size: 1.25em; }
.rte-content :deep(.tiptap h3) { font-size: 1.1em; }
.rte-content :deep(.tiptap p) { margin: 0.4em 0; }
.rte-content :deep(.tiptap ul),
.rte-content :deep(.tiptap ol) {
  margin: 0.45em 0;
  padding-left: 1.5em;
}
.rte-content :deep(.tiptap blockquote) {
  margin: 0.55em 0;
  padding: 0.3em 0.9em;
  border-left: 3px solid var(--color-primary);
  background: var(--color-fill);
  color: var(--color-text-secondary);
}
.rte-content :deep(.tiptap code) {
  padding: 0.12em 0.35em;
  border-radius: 4px;
  font-family: var(--font-family-mono);
  font-size: 0.88em;
  background: var(--color-fill);
}
.rte-content :deep(.tiptap pre) {
  margin: 0.6em 0;
  padding: 10px 12px;
  border-radius: var(--radius-sm);
  background: var(--color-fill);
  overflow-x: auto;
}
.rte-content :deep(.tiptap pre code) {
  padding: 0;
  background: transparent;
}
.rte-content :deep(.tiptap a) {
  color: var(--color-primary);
  text-decoration: underline;
}
.rte-content :deep(.tiptap img) {
  display: block;
  max-width: 100%;
  height: auto;
  margin: 0.6em 0;
  border-radius: var(--radius-sm);
}
.rte-content :deep(.tiptap hr) {
  margin: 0.85em 0;
  border: none;
  border-top: 1px solid var(--color-border);
}

.rte-footer {
  display: flex;
  justify-content: flex-end;
  padding: 4px 12px;
  border-top: 1px solid var(--color-border);
  background: var(--color-bg-container);
}

.rte-counter {
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}

.rte-counter.is-limit {
  color: var(--color-danger);
}
</style>

<script setup lang="ts">
// ImageUpload: 图片卡片墙与头像上传组件，内置纯 Canvas 裁剪、灯箱预览及拖拽/按钮排序。
import { computed, onActivated, onBeforeUnmount, onDeactivated, shallowRef, useTemplateRef, watch } from 'vue'
import { NAvatar, NButton, NModal, NSpin, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { fileApi } from '@/api'
import AppIcon from '@/components/AppIcon.vue'
import type { FileUploadOutput } from '@/types/api'
import { translateError } from '@/utils/error'
import ImageCropModal from './ImageCropModal.vue'
import {
  DEFAULT_IMAGE_ACCEPT,
  moveImage,
  normalizeImageList,
  removeImage,
  toImageValue,
  validateImageFile,
  type CropOutputType,
} from './imageUploadModel'

const value = defineModel<string | string[] | null>('value', { default: null })

const {
  multiple = false,
  maxCount,
  maxSizeMb = 5,
  accept = DEFAULT_IMAGE_ACCEPT,
  shape = 'card',
  size,
  placeholderText,
  disabled = false,
  sortable = true,
  crop = false,
  aspectRatio = 1,
  cropShape,
  cropOutputSize = 512,
  cropOutputType = 'image/png',
  upload,
} = defineProps<{
  multiple?: boolean
  maxCount?: number
  maxSizeMb?: number
  accept?: string
  shape?: 'card' | 'circle'
  size?: number
  placeholderText?: string
  disabled?: boolean
  sortable?: boolean
  crop?: boolean
  aspectRatio?: number
  cropShape?: 'rect' | 'round'
  cropOutputSize?: number
  cropOutputType?: CropOutputType
  upload?: (file: File) => Promise<string>
}>()

const emit = defineEmits<{
  uploaded: [out: FileUploadOutput]
  loadingChange: [loading: boolean]
}>()

const { t } = useI18n()
const message = useMessage()
const fileInput = useTemplateRef<HTMLInputElement>('fileInput')

const uploading = shallowRef(false)
const previewOpen = shallowRef(false)
const previewIndex = shallowRef(0)
const dragIndex = shallowRef<number | null>(null)
const dragOverIndex = shallowRef<number | null>(null)
let unmounted = false
let uploadGeneration = 0
const pendingSelfEmits: string[] = []

function listsEqual(a: string[], b: string[]): boolean {
  return a.length === b.length && a.every((v, i) => v === b[i])
}

const cropQueue = shallowRef<File[]>([])
const cropModalOpen = computed(() => cropQueue.value.length > 0)
const currentCropFile = computed(() => cropQueue.value[0] ?? null)

const effectiveMaxCount = computed(() => (multiple ? (maxCount ?? 9) : 1))
const tileSize = computed(() => size ?? (shape === 'circle' ? 56 : 88))
const effectiveCropShape = computed<'rect' | 'round'>(() => cropShape ?? (shape === 'circle' ? 'round' : 'rect'))
const imageList = computed(() => normalizeImageList(value.value, multiple))
const canAddMore = computed(() => !disabled && (!multiple || imageList.value.length < effectiveMaxCount.value))
const canReorder = computed(() => multiple && sortable && !disabled && imageList.value.length > 1)
const currentPreviewUrl = computed(() => imageList.value[previewIndex.value] ?? '')

function setLoading(next: boolean) {
  uploading.value = next
  emit('loadingChange', next)
}

function updateList(nextList: string[]) {
  const limited = nextList.slice(0, effectiveMaxCount.value)
  pendingSelfEmits.push(JSON.stringify(limited))
  value.value = toImageValue(limited, multiple)
}

watch(imageList, (nextList, prevList) => {
  if (listsEqual(nextList, prevList)) return
  const key = JSON.stringify(nextList)
  const selfIdx = pendingSelfEmits.indexOf(key)
  if (selfIdx >= 0) {
    pendingSelfEmits.splice(0, selfIdx + 1)
    return
  }
  pendingSelfEmits.length = 0
  uploadGeneration += 1
  cropQueue.value = []
  if (uploading.value) {
    setLoading(false)
  }
})

async function performUpload(file: File, expectedGen: number): Promise<string> {
  if (upload) {
    return await upload(file)
  }
  const out = await fileApi.upload(file)
  if (!unmounted && expectedGen === uploadGeneration && !disabled) {
    emit('uploaded', out)
  }
  return out.viewUrl ?? ''
}

function triggerSelect() {
  if (disabled || uploading.value || !canAddMore.value) return
  fileInput.value?.click()
}

async function uploadDirectFiles(files: File[]) {
  const startGen = uploadGeneration
  setLoading(true)
  try {
    const slots = multiple ? Math.max(0, effectiveMaxCount.value - imageList.value.length) : 1
    for (const file of files.slice(0, slots)) {
      const url = await performUpload(file, startGen)
      if (unmounted || startGen !== uploadGeneration || disabled) return
      if (!url) continue
      if (multiple) {
        updateList([...imageList.value, url])
      } else {
        updateList([url])
      }
    }
  } catch (err) {
    if (!unmounted && startGen === uploadGeneration) message.error(translateError(err))
  } finally {
    if (!unmounted && startGen === uploadGeneration) setLoading(false)
  }
}

async function onFileSelected(event: Event) {
  const input = event.target as HTMLInputElement | null
  const rawFiles = Array.from(input?.files ?? [])
  if (input) input.value = ''
  if (rawFiles.length === 0) return

  const validFiles: File[] = []
  for (const file of rawFiles) {
    const errKey = validateImageFile(file, { maxSizeMb, accept })
    if (errKey === 'invalidType') {
      message.error(t('imageUpload.invalidType'))
    } else if (errKey === 'tooLarge') {
      message.error(t('imageUpload.tooLarge', { max: maxSizeMb }))
    } else {
      validFiles.push(file)
    }
  }
  if (validFiles.length === 0) return

  const slots = multiple ? Math.max(0, effectiveMaxCount.value - imageList.value.length) : 1
  const capped = validFiles.slice(0, slots)
  if (capped.length === 0) return

  if (crop) {
    cropQueue.value = capped
    return
  }
  await uploadDirectFiles(capped)
}

async function onCropConfirm(croppedFile: File) {
  const startGen = uploadGeneration
  setLoading(true)
  try {
    const url = await performUpload(croppedFile, startGen)
    if (unmounted || startGen !== uploadGeneration || disabled) return
    if (url) {
      if (multiple) {
        updateList([...imageList.value, url])
      } else {
        updateList([url])
      }
    }
    cropQueue.value = cropQueue.value.slice(1)
  } catch (err) {
    if (!unmounted && startGen === uploadGeneration) message.error(translateError(err))
  } finally {
    if (!unmounted && startGen === uploadGeneration) setLoading(false)
  }
}

function onCropCancel() {
  cropQueue.value = []
}

function openPreview(index: number) {
  if (!imageList.value[index]) return
  previewIndex.value = index
  previewOpen.value = true
}

function stepPreview(delta: number) {
  const total = imageList.value.length
  if (total <= 1) return
  previewIndex.value = (previewIndex.value + delta + total) % total
}

function handleRemove(index: number) {
  if (disabled || uploading.value) return
  updateList(removeImage(imageList.value, index))
}

function handleMove(fromIndex: number, delta: number) {
  if (!canReorder.value || uploading.value) return
  updateList(moveImage(imageList.value, fromIndex, fromIndex + delta))
}

function onDragStart(index: number, event: DragEvent) {
  if (!canReorder.value) return
  dragIndex.value = index
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move'
    event.dataTransfer.setData('text/plain', String(index))
  }
}

function onDragOver(index: number) {
  if (dragIndex.value === null || dragIndex.value === index) return
  dragOverIndex.value = index
}

function onDrop(index: number) {
  const from = dragIndex.value
  dragIndex.value = null
  dragOverIndex.value = null
  if (from === null || from === index) return
  updateList(moveImage(imageList.value, from, index))
}

function onDragEnd() {
  dragIndex.value = null
  dragOverIndex.value = null
}

function onPreviewKeydown(event: KeyboardEvent) {
  if (!previewOpen.value) return
  if (event.key === 'ArrowLeft') stepPreview(-1)
  if (event.key === 'ArrowRight') stepPreview(1)
}

watch(previewOpen, (open) => {
  if (open) {
    window.addEventListener('keydown', onPreviewKeydown)
  } else {
    window.removeEventListener('keydown', onPreviewKeydown)
  }
})

watch(
  () => imageList.value.length,
  (len) => {
    if (len <= 0) {
      previewOpen.value = false
      previewIndex.value = 0
      return
    }
    if (previewIndex.value >= len) {
      previewIndex.value = len - 1
    }
  },
)

const isActive = shallowRef(true)

onActivated(() => {
  isActive.value = true
})

onDeactivated(() => {
  isActive.value = false
  previewOpen.value = false
})

watch([isActive, uploading], ([active, busy]) => {
  if (!active && !busy && cropQueue.value.length > 0) {
    cropQueue.value = []
  }
})

onBeforeUnmount(() => {
  unmounted = true
  window.removeEventListener('keydown', onPreviewKeydown)
})
</script>

<template>
  <div class="tenon-image-upload">
    <input
      ref="fileInput"
      type="file"
      class="sr-input"
      tabindex="-1"
      aria-hidden="true"
      :accept="accept"
      :multiple="multiple"
      :disabled="disabled || uploading"
      @change="onFileSelected"
    >

    <!-- 圆形头像模式 -->
    <div v-if="shape === 'circle'" class="avatar-row">
      <button
        type="button"
        class="avatar-preview-btn"
        :class="{ 'is-clickable': imageList.length > 0 }"
        :style="{ width: `${tileSize}px`, height: `${tileSize}px` }"
        :disabled="disabled && imageList.length === 0"
        :aria-label="imageList.length > 0 ? t('imageUpload.preview') : t('imageUpload.upload')"
        @click="imageList.length > 0 ? openPreview(0) : triggerSelect()"
      >
        <n-avatar round :size="tileSize" :src="imageList[0] || undefined" class="avatar-img">
          <template #fallback>
            <span v-if="placeholderText">{{ placeholderText }}</span>
            <AppIcon v-else icon="ph:image" :size="Math.round(tileSize * 0.42)" />
          </template>
          <template v-if="!imageList[0]">
            <span v-if="placeholderText">{{ placeholderText }}</span>
            <AppIcon v-else icon="ph:image" :size="Math.round(tileSize * 0.42)" />
          </template>
        </n-avatar>
      </button>

      <div v-if="!disabled" class="avatar-actions">
        <n-button
          size="small"
          :loading="uploading"
          :disabled="uploading"
          @click="triggerSelect"
        >
          <template #icon><AppIcon icon="ph:upload-simple" :size="14" /></template>
          {{
            uploading
              ? t('imageUpload.uploading')
              : (imageList.length > 0 ? t('imageUpload.change') : t('imageUpload.upload'))
          }}
        </n-button>
        <n-button
          v-if="imageList.length > 0"
          size="small"
          quaternary
          type="error"
          :disabled="uploading"
          :title="t('imageUpload.remove')"
          :aria-label="t('imageUpload.remove')"
          @click="handleRemove(0)"
        >
          <template #icon><AppIcon icon="ph:trash" :size="14" /></template>
        </n-button>
      </div>
    </div>

    <!-- 卡片墙模式 -->
    <div v-else class="card-wall">
      <div
        v-for="(url, index) in imageList"
        :key="`${index}-${url}`"
        class="image-card"
        :class="{ 'is-drag-over': dragOverIndex === index }"
        :style="{ width: `${tileSize}px`, height: `${tileSize}px` }"
        :draggable="canReorder && !uploading"
        @dragstart="onDragStart(index, $event)"
        @dragover.prevent="onDragOver(index)"
        @drop.prevent="onDrop(index)"
        @dragend="onDragEnd"
      >
        <img :src="url" alt="" class="card-thumb">
        <div class="card-overlay">
          <button
            type="button"
            class="overlay-btn"
            :title="t('imageUpload.preview')"
            :aria-label="t('imageUpload.preview')"
            @click="openPreview(index)"
          >
            <AppIcon icon="ph:eye" :size="15" />
          </button>
          <button
            v-if="canReorder && index > 0"
            type="button"
            class="overlay-btn"
            :disabled="uploading"
            :title="t('imageUpload.moveLeft')"
            :aria-label="t('imageUpload.moveLeft')"
            @click="handleMove(index, -1)"
          >
            <AppIcon icon="ph:arrow-left" :size="14" />
          </button>
          <button
            v-if="canReorder && index < imageList.length - 1"
            type="button"
            class="overlay-btn"
            :disabled="uploading"
            :title="t('imageUpload.moveRight')"
            :aria-label="t('imageUpload.moveRight')"
            @click="handleMove(index, 1)"
          >
            <AppIcon icon="ph:arrow-right" :size="14" />
          </button>
          <button
            v-if="!disabled"
            type="button"
            class="overlay-btn is-danger"
            :disabled="uploading"
            :title="t('imageUpload.remove')"
            :aria-label="t('imageUpload.remove')"
            @click="handleRemove(index)"
          >
            <AppIcon icon="ph:trash" :size="14" />
          </button>
        </div>
      </div>

      <button
        v-if="canAddMore"
        type="button"
        class="upload-tile"
        :class="{ 'is-loading': uploading }"
        :style="{ width: `${tileSize}px`, height: `${tileSize}px` }"
        :disabled="uploading"
        :aria-label="t('imageUpload.upload')"
        @click="triggerSelect"
      >
        <n-spin v-if="uploading" :size="20" />
        <template v-else>
          <AppIcon icon="ph:plus" :size="22" class="tile-icon" />
          <span class="tile-text">{{ t('imageUpload.upload') }}</span>
          <span v-if="multiple" class="tile-count">{{ imageList.length }}/{{ effectiveMaxCount }}</span>
        </template>
      </button>
    </div>

    <ImageCropModal
      :show="cropModalOpen"
      :file="currentCropFile"
      :aspect-ratio="aspectRatio"
      :crop-shape="effectiveCropShape"
      :output-size="cropOutputSize"
      :output-type="cropOutputType"
      :uploading="uploading"
      @update:show="(v) => { if (!v) onCropCancel() }"
      @confirm="onCropConfirm"
      @cancel="onCropCancel"
    />

    <!-- 灯箱预览 -->
    <n-modal
      v-model:show="previewOpen"
      preset="card"
      :title="imageList.length > 1 ? `${t('imageUpload.preview')} (${previewIndex + 1}/${imageList.length})` : t('imageUpload.preview')"
      style="width: auto; max-width: 90vw"
    >
      <div class="lightbox-body">
        <n-button
          v-if="imageList.length > 1"
          circle
          secondary
          :aria-label="t('imageUpload.prev')"
          @click="stepPreview(-1)"
        >
          <template #icon><AppIcon icon="ph:arrow-left" :size="16" /></template>
        </n-button>
        <img v-if="currentPreviewUrl" :src="currentPreviewUrl" alt="" class="lightbox-img">
        <n-button
          v-if="imageList.length > 1"
          circle
          secondary
          :aria-label="t('imageUpload.next')"
          @click="stepPreview(1)"
        >
          <template #icon><AppIcon icon="ph:arrow-right" :size="16" /></template>
        </n-button>
      </div>
    </n-modal>
  </div>
</template>

<style scoped>
.tenon-image-upload {
  display: inline-block;
  max-width: 100%;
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

.avatar-row {
  display: flex;
  align-items: center;
  gap: var(--space-12);
}

.avatar-preview-btn {
  padding: 0;
  border: none;
  background: transparent;
  border-radius: 50%;
  flex-shrink: 0;
  cursor: pointer;
  transition: transform var(--motion-duration-feedback) var(--motion-ease-standard);
}

.avatar-preview-btn:disabled {
  cursor: default;
}

.avatar-preview-btn.is-clickable:hover {
  transform: scale(1.03);
}

.avatar-img {
  display: flex;
}

.avatar-actions {
  display: flex;
  align-items: center;
  gap: var(--space-8);
}

.card-wall {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-8);
}

.image-card {
  position: relative;
  border-radius: var(--radius-md);
  border: 1px solid var(--color-border);
  background: var(--color-fill);
  overflow: hidden;
  flex-shrink: 0;
}

.image-card.is-drag-over {
  border-color: var(--color-primary);
  box-shadow: 0 0 0 2px var(--color-primary-light);
}

.card-thumb {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}

.card-overlay {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  flex-wrap: wrap;
  gap: 4px;
  padding: 4px;
  background: var(--color-mask);
  opacity: 0;
  transition: opacity var(--motion-duration-feedback) var(--motion-ease-standard);
}

.image-card:hover .card-overlay,
.image-card:focus-within .card-overlay {
  opacity: 1;
}

.overlay-btn {
  width: 26px;
  height: 26px;
  border: none;
  border-radius: var(--radius-sm);
  background: rgba(255, 255, 255, 0.16);
  color: #ffffff;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
}

.overlay-btn:disabled {
  cursor: not-allowed;
  opacity: 0.45;
}

.overlay-btn:hover:not(:disabled) {
  background: rgba(255, 255, 255, 0.28);
}

.overlay-btn.is-danger:hover:not(:disabled) {
  background: var(--color-danger);
}

.upload-tile {
  border-radius: var(--radius-md);
  border: 1px dashed var(--color-border-strong);
  background: var(--color-bg-container);
  color: var(--color-text-secondary);
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 4px;
  padding: 6px;
  cursor: pointer;
  flex-shrink: 0;
  transition: border-color var(--motion-duration-feedback) var(--motion-ease-standard),
    color var(--motion-duration-feedback) var(--motion-ease-standard);
}

.upload-tile:hover:not(:disabled) {
  border-color: var(--color-primary);
  color: var(--color-primary);
}

.upload-tile:disabled {
  cursor: not-allowed;
  opacity: 0.65;
}

.tile-text {
  font-size: var(--font-size-xs);
  line-height: 1.2;
  text-align: center;
}

.tile-count {
  font-size: 11px;
  color: var(--color-text-tertiary);
}

.lightbox-body {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: var(--space-12);
}

.lightbox-img {
  max-width: 78vw;
  max-height: 75vh;
  object-fit: contain;
  border-radius: var(--radius-sm);
}
</style>

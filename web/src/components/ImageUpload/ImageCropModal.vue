<script setup lang="ts">
// ImageCropModal: 零第三方依赖 Canvas 图片裁剪弹窗，支持拖拽平移、滚轮/滑块缩放与 90 度旋转。
import { computed, onBeforeUnmount, shallowRef, useId, useTemplateRef, watch } from 'vue'
import { NButton, NModal, NSlider, NSpace, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import {
  clampOffset,
  computeBaseScale,
  computeCropFrame,
  cropImageToFile,
  type CropOutputType,
} from './imageUploadModel'

const MAX_STAGE_SIZE = 320

const {
  show,
  file,
  aspectRatio = 1,
  cropShape = 'rect',
  outputSize = 512,
  outputType = 'image/png',
  uploading = false,
} = defineProps<{
  show: boolean
  file: File | null
  aspectRatio?: number
  cropShape?: 'rect' | 'round'
  outputSize?: number
  outputType?: CropOutputType
  uploading?: boolean
}>()

const emit = defineEmits<{
  'update:show': [show: boolean]
  confirm: [file: File]
  cancel: []
}>()

const { t } = useI18n()
const message = useMessage()
const zoomLabelId = useId()
const imgEl = useTemplateRef<HTMLImageElement>('imgEl')

const stageSize = shallowRef(MAX_STAGE_SIZE)
const objectUrl = shallowRef('')
const naturalW = shallowRef(0)
const naturalH = shallowRef(0)
const zoom = shallowRef(1)
const rotation = shallowRef(0)
const offsetX = shallowRef(0)
const offsetY = shallowRef(0)
const cropping = shallowRef(false)
const dragging = shallowRef(false)

let dragStartX = 0
let dragStartY = 0
let dragOriginX = 0
let dragOriginY = 0
let activePointerId: number | null = null

const frame = computed(() => computeCropFrame(stageSize.value, stageSize.value, aspectRatio, 24))
const baseScale = computed(() =>
  computeBaseScale(naturalW.value, naturalH.value, frame.value.width, frame.value.height, rotation.value),
)
const effectiveScale = computed(() => baseScale.value * zoom.value)
const ready = computed(() => naturalW.value > 0 && naturalH.value > 0)

const imageStyle = computed(() => {
  const w = naturalW.value * baseScale.value
  const h = naturalH.value * baseScale.value
  return {
    width: `${w}px`,
    height: `${h}px`,
    marginLeft: `${-w / 2}px`,
    marginTop: `${-h / 2}px`,
    transform: `translate(${offsetX.value}px, ${offsetY.value}px) scale(${zoom.value}) rotate(${rotation.value}deg)`,
  }
})

const frameStyle = computed(() => ({
  width: `${frame.value.width}px`,
  height: `${frame.value.height}px`,
  left: `${frame.value.x}px`,
  top: `${frame.value.y}px`,
}))

function resetTransform() {
  zoom.value = 1
  rotation.value = 0
  offsetX.value = 0
  offsetY.value = 0
}

function applyClampedOffset(nextX: number, nextY: number) {
  const clamped = clampOffset(
    nextX,
    nextY,
    naturalW.value,
    naturalH.value,
    frame.value.width,
    frame.value.height,
    effectiveScale.value,
    rotation.value,
  )
  offsetX.value = clamped.x
  offsetY.value = clamped.y
}

function revokeUrl(url: string) {
  if (url) URL.revokeObjectURL(url)
}

function syncStageSize() {
  if (typeof window === 'undefined') return
  stageSize.value = Math.min(MAX_STAGE_SIZE, Math.max(200, window.innerWidth - 88))
}

watch(
  () => [ready.value, frame.value.width, frame.value.height, effectiveScale.value] as const,
  ([isReady]) => {
    if (!isReady) return
    applyClampedOffset(offsetX.value, offsetY.value)
  },
)

watch(
  () => [show, file] as const,
  ([isOpen, nextFile], _prev, onCleanup) => {
    resetTransform()
    naturalW.value = 0
    naturalH.value = 0
    if (isOpen && typeof window !== 'undefined') {
      syncStageSize()
      window.addEventListener('resize', syncStageSize)
      onCleanup(() => window.removeEventListener('resize', syncStageSize))
    }
    if (!isOpen || !nextFile) {
      objectUrl.value = ''
      return
    }
    const created = URL.createObjectURL(nextFile)
    objectUrl.value = created
    onCleanup(() => {
      revokeUrl(created)
    })
  },
  { immediate: true },
)

onBeforeUnmount(() => {
  if (typeof window !== 'undefined') {
    window.removeEventListener('resize', syncStageSize)
  }
  revokeUrl(objectUrl.value)
})

function onImageLoad(event: Event) {
  const el = event.target as HTMLImageElement | null
  if (!el) return
  naturalW.value = el.naturalWidth
  naturalH.value = el.naturalHeight
  resetTransform()
}

function onImageError() {
  naturalW.value = 0
  naturalH.value = 0
  message.error(t('imageUpload.loadFailed'))
}

function onPointerDown(event: PointerEvent) {
  if (!ready.value || uploading || cropping.value) return
  const target = event.currentTarget as HTMLElement | null
  target?.setPointerCapture?.(event.pointerId)
  activePointerId = event.pointerId
  dragging.value = true
  dragStartX = event.clientX
  dragStartY = event.clientY
  dragOriginX = offsetX.value
  dragOriginY = offsetY.value
}

function onPointerMove(event: PointerEvent) {
  if (!dragging.value || event.pointerId !== activePointerId) return
  applyClampedOffset(
    dragOriginX + (event.clientX - dragStartX),
    dragOriginY + (event.clientY - dragStartY),
  )
}

function onPointerUp(event: PointerEvent) {
  if (event.pointerId !== activePointerId) return
  const target = event.currentTarget as HTMLElement | null
  if (target?.hasPointerCapture?.(event.pointerId)) {
    target.releasePointerCapture(event.pointerId)
  }
  dragging.value = false
  activePointerId = null
}

function onWheel(event: WheelEvent) {
  if (!ready.value) return
  const delta = event.deltaY < 0 ? 0.1 : -0.1
  zoom.value = Number(Math.min(3, Math.max(1, zoom.value + delta)).toFixed(2))
  applyClampedOffset(offsetX.value, offsetY.value)
}

function onZoomChange(val: number) {
  zoom.value = val
  applyClampedOffset(offsetX.value, offsetY.value)
}

function rotateBy(deg: number) {
  rotation.value = ((rotation.value + deg) % 360 + 360) % 360
  applyClampedOffset(offsetX.value, offsetY.value)
}

function onStageKeydown(event: KeyboardEvent) {
  if (!ready.value || uploading || cropping.value) return
  const step = event.shiftKey ? 24 : 10
  if (event.key === 'ArrowLeft') {
    event.preventDefault()
    applyClampedOffset(offsetX.value - step, offsetY.value)
  } else if (event.key === 'ArrowRight') {
    event.preventDefault()
    applyClampedOffset(offsetX.value + step, offsetY.value)
  } else if (event.key === 'ArrowUp') {
    event.preventDefault()
    applyClampedOffset(offsetX.value, offsetY.value - step)
  } else if (event.key === 'ArrowDown') {
    event.preventDefault()
    applyClampedOffset(offsetX.value, offsetY.value + step)
  } else if (event.key === '+' || event.key === '=') {
    event.preventDefault()
    onZoomChange(Number(Math.min(3, zoom.value + 0.1).toFixed(2)))
  } else if (event.key === '-') {
    event.preventDefault()
    onZoomChange(Number(Math.max(1, zoom.value - 0.1).toFixed(2)))
  }
}

function close() {
  if (uploading || cropping.value) return
  emit('update:show', false)
  emit('cancel')
}

async function confirmCrop() {
  if (!ready.value || !imgEl.value || uploading || cropping.value) return
  cropping.value = true
  try {
    const cropped = await cropImageToFile(imgEl.value, {
      frameW: frame.value.width,
      frameH: frame.value.height,
      scale: effectiveScale.value,
      offsetX: offsetX.value,
      offsetY: offsetY.value,
      rotation: rotation.value,
      aspectRatio,
      maxOutputSize: outputSize,
      outputType,
      fileName: file?.name,
    })
    emit('confirm', cropped)
  } catch {
    message.error(t('imageUpload.cropFailed'))
  } finally {
    cropping.value = false
  }
}
</script>

<template>
  <n-modal
    :show="show"
    preset="card"
    :title="t('imageUpload.cropTitle')"
    :mask-closable="!uploading && !cropping"
    :closable="!uploading && !cropping"
    class="tenon-crop-modal"
    style="width: min(440px, 92vw)"
    @update:show="(v) => { if (!v) close() }"
  >
    <div class="crop-body">
      <div
        class="crop-stage"
        :class="{ 'is-dragging': dragging }"
        :style="{ width: `${stageSize}px`, height: `${stageSize}px` }"
        tabindex="0"
        role="application"
        :aria-label="t('imageUpload.cropHint')"
        @pointerdown="onPointerDown"
        @pointermove="onPointerMove"
        @pointerup="onPointerUp"
        @pointercancel="onPointerUp"
        @wheel.prevent="onWheel"
        @keydown="onStageKeydown"
      >
        <img
          v-if="objectUrl"
          ref="imgEl"
          :src="objectUrl"
          alt=""
          class="crop-source"
          :style="imageStyle"
          draggable="false"
          @load="onImageLoad"
          @error="onImageError"
        >
        <div
          class="crop-mask"
          :class="{ 'is-round': cropShape === 'round' }"
          :style="frameStyle"
        >
          <span v-if="cropShape !== 'round'" class="crop-grid" />
        </div>
      </div>

      <p class="crop-hint">{{ t('imageUpload.cropHint') }}</p>

      <div class="crop-controls">
        <span :id="zoomLabelId" class="crop-label">{{ t('imageUpload.zoom') }}</span>
        <n-slider
          :value="zoom"
          :min="1"
          :max="3"
          :step="0.02"
          :disabled="!ready || uploading"
          role="group"
          :aria-labelledby="zoomLabelId"
          class="crop-slider"
          @update:value="onZoomChange"
        />
        <n-space :size="6" class="crop-actions">
          <n-button
            size="small"
            quaternary
            :disabled="!ready || uploading"
            :title="t('imageUpload.rotateLeft')"
            :aria-label="t('imageUpload.rotateLeft')"
            @click="rotateBy(-90)"
          >
            <template #icon><AppIcon icon="ph:arrow-counter-clockwise" :size="15" /></template>
          </n-button>
          <n-button
            size="small"
            quaternary
            :disabled="!ready || uploading"
            :title="t('imageUpload.rotateRight')"
            :aria-label="t('imageUpload.rotateRight')"
            @click="rotateBy(90)"
          >
            <template #icon><AppIcon icon="ph:arrow-clockwise" :size="15" /></template>
          </n-button>
          <n-button
            size="small"
            quaternary
            :disabled="!ready || uploading"
            @click="resetTransform"
          >
            {{ t('imageUpload.reset') }}
          </n-button>
        </n-space>
      </div>
    </div>

    <template #footer>
      <div class="crop-footer">
        <n-button :disabled="uploading || cropping" @click="close">
          {{ t('common.cancel') }}
        </n-button>
        <n-button
          type="primary"
          :loading="uploading || cropping"
          :disabled="!ready"
          @click="confirmCrop"
        >
          <template #icon><AppIcon icon="ph:crop" :size="15" /></template>
          {{ t('imageUpload.confirmCrop') }}
        </n-button>
      </div>
    </template>
  </n-modal>
</template>

<style scoped>
.crop-body {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: var(--space-12);
}

.crop-stage {
  position: relative;
  width: 320px;
  height: 320px;
  max-width: 100%;
  overflow: hidden;
  border-radius: var(--radius-md);
  background: #14161c;
  cursor: grab;
  touch-action: none;
  user-select: none;
  outline: none;
}

.crop-stage:focus-visible {
  box-shadow: 0 0 0 2px var(--color-primary);
}

.crop-stage.is-dragging {
  cursor: grabbing;
}

.crop-source {
  position: absolute;
  left: 50%;
  top: 50%;
  max-width: none;
  max-height: none;
  transform-origin: center center;
  pointer-events: none;
}

.crop-mask {
  position: absolute;
  border: 2px solid #ffffff;
  box-shadow: 0 0 0 9999px rgba(0, 0, 0, 0.56);
  pointer-events: none;
}

.crop-mask.is-round {
  border-radius: 50%;
}

.crop-grid {
  position: absolute;
  inset: 0;
  background:
    linear-gradient(to right, rgba(255, 255, 255, 0.22) 1px, transparent 1px) 33.33% 0 / 33.33% 100%,
    linear-gradient(to bottom, rgba(255, 255, 255, 0.22) 1px, transparent 1px) 0 33.33% / 100% 33.33%;
}

.crop-hint {
  margin: 0;
  font-size: var(--font-size-xs);
  color: var(--color-text-tertiary);
}

.crop-controls {
  display: flex;
  align-items: center;
  gap: var(--space-12);
  width: 100%;
}

.crop-label {
  font-size: var(--font-size-sm);
  color: var(--color-text-secondary);
  white-space: nowrap;
}

.crop-slider {
  flex: 1;
  min-width: 0;
}

.crop-actions {
  flex-shrink: 0;
}

.crop-footer {
  display: flex;
  justify-content: flex-end;
  gap: var(--space-8);
}
</style>

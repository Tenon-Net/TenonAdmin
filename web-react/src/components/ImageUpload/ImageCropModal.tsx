import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react'
import { App, Button, Modal, Slider, Space } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import {
  clampOffset,
  computeBaseScale,
  computeCropFrame,
  cropImageToFile,
  type CropOutputType,
} from './imageUploadModel'
import './image-upload.css'

const MAX_STAGE_SIZE = 320

function computeResponsiveStageSize(): number {
  if (typeof window === 'undefined') return MAX_STAGE_SIZE
  return Math.min(MAX_STAGE_SIZE, Math.max(200, window.innerWidth - 88))
}

function computeModalWidth(): number {
  if (typeof window === 'undefined') return 440
  return Math.min(440, Math.round(window.innerWidth * 0.92))
}

export interface ImageCropModalProps {
  open: boolean
  file: File | null
  aspectRatio?: number
  cropShape?: 'rect' | 'round'
  outputSize?: number
  outputType?: CropOutputType
  uploading?: boolean
  onConfirm: (file: File) => void | Promise<void>
  onCancel: () => void
}

/** 零第三方依赖 Canvas 图片裁剪弹窗，支持拖拽平移、滚轮/滑块缩放、键盘微调与 90 度旋转。 */
export function ImageCropModal({
  open,
  file,
  aspectRatio = 1,
  cropShape = 'rect',
  outputSize = 512,
  outputType = 'image/png',
  uploading = false,
  onConfirm,
  onCancel,
}: ImageCropModalProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const zoomLabelId = useId()
  const imgRef = useRef<HTMLImageElement | null>(null)
  const [stageEl, setStageEl] = useState<HTMLDivElement | null>(null)
  const dragRef = useRef<{
    pointerId: number | null
    startX: number
    startY: number
    originX: number
    originY: number
  }>({ pointerId: null, startX: 0, startY: 0, originX: 0, originY: 0 })

  const [stageSize, setStageSize] = useState(computeResponsiveStageSize)
  const [modalWidth, setModalWidth] = useState(computeModalWidth)
  const [objectUrl, setObjectUrl] = useState('')
  const [naturalSize, setNaturalSize] = useState({ width: 0, height: 0 })
  const [zoom, setZoom] = useState(1)
  const [rotation, setRotation] = useState(0)
  const [offset, setOffset] = useState({ x: 0, y: 0 })
  const [cropping, setCropping] = useState(false)
  const [dragging, setDragging] = useState(false)

  const frame = useMemo(
    () => computeCropFrame(stageSize, stageSize, aspectRatio, 24),
    [stageSize, aspectRatio],
  )
  const baseScale = useMemo(
    () => computeBaseScale(naturalSize.width, naturalSize.height, frame.width, frame.height, rotation),
    [naturalSize.width, naturalSize.height, frame.width, frame.height, rotation],
  )
  const effectiveScale = baseScale * zoom
  const ready = naturalSize.width > 0 && naturalSize.height > 0

  const resetTransform = useCallback(() => {
    setZoom(1)
    setRotation(0)
    setOffset({ x: 0, y: 0 })
  }, [])

  useEffect(() => {
    if (!open || typeof window === 'undefined') return
    const onResize = () => {
      setStageSize(computeResponsiveStageSize())
      setModalWidth(computeModalWidth())
    }
    onResize()
    window.addEventListener('resize', onResize)
    return () => window.removeEventListener('resize', onResize)
  }, [open])

  useEffect(() => {
    if (!ready) return
    setOffset((prev) => {
      const clamped = clampOffset(
        prev.x,
        prev.y,
        naturalSize.width,
        naturalSize.height,
        frame.width,
        frame.height,
        effectiveScale,
        rotation,
      )
      return clamped.x === prev.x && clamped.y === prev.y ? prev : clamped
    })
  }, [ready, naturalSize.width, naturalSize.height, frame.width, frame.height, effectiveScale, rotation])

  useEffect(() => {
    resetTransform()
    setNaturalSize({ width: 0, height: 0 })
    if (!open || !file) {
      setObjectUrl('')
      return
    }
    const created = URL.createObjectURL(file)
    setObjectUrl(created)
    return () => {
      URL.revokeObjectURL(created)
    }
  }, [open, file, resetTransform])

  const applyClampedOffset = useCallback(
    (nextX: number, nextY: number, nextScale = effectiveScale, nextRotation = rotation) => {
      const clamped = clampOffset(
        nextX,
        nextY,
        naturalSize.width,
        naturalSize.height,
        frame.width,
        frame.height,
        nextScale,
        nextRotation,
      )
      setOffset(clamped)
    },
    [effectiveScale, rotation, naturalSize.width, naturalSize.height, frame.width, frame.height],
  )

  const wheelStateRef = useRef({
    ready,
    zoom,
    offset,
    baseScale,
    rotation,
    applyClampedOffset,
  })
  wheelStateRef.current = { ready, zoom, offset, baseScale, rotation, applyClampedOffset }

  useEffect(() => {
    if (!stageEl) return
    const onWheel = (e: WheelEvent) => {
      const cur = wheelStateRef.current
      if (!cur.ready) return
      e.preventDefault()
      const delta = e.deltaY < 0 ? 0.1 : -0.1
      const nextZoom = Number(Math.min(3, Math.max(1, cur.zoom + delta)).toFixed(2))
      setZoom(nextZoom)
      cur.applyClampedOffset(cur.offset.x, cur.offset.y, cur.baseScale * nextZoom, cur.rotation)
    }
    stageEl.addEventListener('wheel', onWheel, { passive: false })
    return () => stageEl.removeEventListener('wheel', onWheel)
  }, [stageEl])

  const handleClose = () => {
    if (uploading || cropping) return
    onCancel()
  }

  const handleRotate = (deg: number) => {
    const nextRot = ((rotation + deg) % 360 + 360) % 360
    const nextBase = computeBaseScale(naturalSize.width, naturalSize.height, frame.width, frame.height, nextRot)
    setRotation(nextRot)
    applyClampedOffset(offset.x, offset.y, nextBase * zoom, nextRot)
  }

  const handleConfirm = async () => {
    if (!ready || !imgRef.current || uploading || cropping) return
    setCropping(true)
    try {
      let cropped: File
      try {
        cropped = await cropImageToFile(imgRef.current, {
          frameW: frame.width,
          frameH: frame.height,
          scale: effectiveScale,
          offsetX: offset.x,
          offsetY: offset.y,
          rotation,
          aspectRatio,
          maxOutputSize: outputSize,
          outputType,
          fileName: file?.name,
        })
      } catch {
        message.error(t('imageUpload.cropFailed'))
        return
      }
      await onConfirm(cropped)
    } catch {
      // 外部 onConfirm 自行提示上传/业务错误，不误报裁剪失败
    } finally {
      setCropping(false)
    }
  }

  const displayW = naturalSize.width * baseScale
  const displayH = naturalSize.height * baseScale

  return (
    <Modal
      open={open}
      title={t('imageUpload.cropTitle')}
      width={modalWidth}
      mask={{ closable: !uploading && !cropping }}
      keyboard={!uploading && !cropping}
      closable={!uploading && !cropping}
      destroyOnHidden
      onCancel={handleClose}
      footer={
        <Space>
          <Button disabled={uploading || cropping} onClick={handleClose}>
            {t('common.cancel')}
          </Button>
          <Button
            type="primary"
            loading={uploading || cropping}
            disabled={!ready}
            icon={<AppIcon icon="ph:crop" size={15} />}
            onClick={handleConfirm}
          >
            {t('imageUpload.confirmCrop')}
          </Button>
        </Space>
      }
    >
      <div className="tenon-crop__body">
        <div
          ref={setStageEl}
          className={`tenon-crop__stage${dragging ? ' is-dragging' : ''}`}
          style={{ width: stageSize, height: stageSize }}
          tabIndex={0}
          role="application"
          aria-label={t('imageUpload.cropHint')}
          onPointerDown={(e) => {
            if (!ready || uploading || cropping) return
            e.currentTarget.setPointerCapture?.(e.pointerId)
            dragRef.current = {
              pointerId: e.pointerId,
              startX: e.clientX,
              startY: e.clientY,
              originX: offset.x,
              originY: offset.y,
            }
            setDragging(true)
          }}
          onPointerMove={(e) => {
            if (!dragging || dragRef.current.pointerId !== e.pointerId) return
            applyClampedOffset(
              dragRef.current.originX + (e.clientX - dragRef.current.startX),
              dragRef.current.originY + (e.clientY - dragRef.current.startY),
            )
          }}
          onPointerUp={(e) => {
            if (dragRef.current.pointerId !== e.pointerId) return
            if (e.currentTarget.hasPointerCapture?.(e.pointerId)) {
              e.currentTarget.releasePointerCapture(e.pointerId)
            }
            dragRef.current.pointerId = null
            setDragging(false)
          }}
          onPointerCancel={(e) => {
            if (dragRef.current.pointerId !== e.pointerId) return
            dragRef.current.pointerId = null
            setDragging(false)
          }}
          onKeyDown={(e) => {
            if (!ready || uploading || cropping) return
            const step = e.shiftKey ? 24 : 10
            if (e.key === 'ArrowLeft') {
              e.preventDefault()
              applyClampedOffset(offset.x - step, offset.y)
            } else if (e.key === 'ArrowRight') {
              e.preventDefault()
              applyClampedOffset(offset.x + step, offset.y)
            } else if (e.key === 'ArrowUp') {
              e.preventDefault()
              applyClampedOffset(offset.x, offset.y - step)
            } else if (e.key === 'ArrowDown') {
              e.preventDefault()
              applyClampedOffset(offset.x, offset.y + step)
            } else if (e.key === '+' || e.key === '=') {
              e.preventDefault()
              const nextZoom = Number(Math.min(3, zoom + 0.1).toFixed(2))
              setZoom(nextZoom)
              applyClampedOffset(offset.x, offset.y, baseScale * nextZoom, rotation)
            } else if (e.key === '-') {
              e.preventDefault()
              const nextZoom = Number(Math.max(1, zoom - 0.1).toFixed(2))
              setZoom(nextZoom)
              applyClampedOffset(offset.x, offset.y, baseScale * nextZoom, rotation)
            }
          }}
        >
          {objectUrl && (
            <img
              ref={imgRef}
              src={objectUrl}
              alt=""
              className="tenon-crop__source"
              style={{
                width: displayW,
                height: displayH,
                marginLeft: -displayW / 2,
                marginTop: -displayH / 2,
                transform: `translate(${offset.x}px, ${offset.y}px) scale(${zoom}) rotate(${rotation}deg)`,
              }}
              draggable={false}
              onLoad={(e) => {
                const el = e.currentTarget
                setNaturalSize({ width: el.naturalWidth, height: el.naturalHeight })
                resetTransform()
              }}
              onError={() => {
                setNaturalSize({ width: 0, height: 0 })
                message.error(t('imageUpload.loadFailed'))
              }}
            />
          )}
          <div
            className={`tenon-crop__mask${cropShape === 'round' ? ' is-round' : ''}`}
            style={{ width: frame.width, height: frame.height, left: frame.x, top: frame.y }}
          >
            {cropShape !== 'round' && <span className="tenon-crop__grid" />}
          </div>
        </div>

        <p className="tenon-crop__hint">{t('imageUpload.cropHint')}</p>

        <div className="tenon-crop__controls">
          <span id={zoomLabelId} className="tenon-crop__label">{t('imageUpload.zoom')}</span>
          <Slider
            className="tenon-crop__slider"
            min={1}
            max={3}
            step={0.02}
            value={zoom}
            disabled={!ready || uploading}
            ariaLabelledByForHandle={zoomLabelId}
            onChange={(val) => {
              const nextZoom = Array.isArray(val) ? val[0] : val
              setZoom(nextZoom)
              applyClampedOffset(offset.x, offset.y, baseScale * nextZoom, rotation)
            }}
          />
          <Space size={4}>
            <Button
              size="small"
              type="text"
              disabled={!ready || uploading}
              title={t('imageUpload.rotateLeft')}
              aria-label={t('imageUpload.rotateLeft')}
              icon={<AppIcon icon="ph:arrow-counter-clockwise" size={15} />}
              onClick={() => handleRotate(-90)}
            />
            <Button
              size="small"
              type="text"
              disabled={!ready || uploading}
              title={t('imageUpload.rotateRight')}
              aria-label={t('imageUpload.rotateRight')}
              icon={<AppIcon icon="ph:arrow-clockwise" size={15} />}
              onClick={() => handleRotate(90)}
            />
            <Button size="small" type="text" disabled={!ready || uploading} onClick={resetTransform}>
              {t('imageUpload.reset')}
            </Button>
          </Space>
        </div>
      </div>
    </Modal>
  )
}

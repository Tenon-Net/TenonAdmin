import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { App, Avatar, Button, Modal, Spin } from 'antd'
import { useTranslation } from 'react-i18next'
import { fileApi } from '@/api'
import { AppIcon } from '@/components/AppIcon'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import type { FileUploadOutput } from '@/types/api'
import { translateError } from '@/utils/error'
import { ImageCropModal } from './ImageCropModal'
import {
  DEFAULT_IMAGE_ACCEPT,
  moveImage,
  normalizeImageList,
  removeImage,
  toImageValue,
  validateImageFile,
  type CropOutputType,
} from './imageUploadModel'
import './image-upload.css'

export interface ImageUploadProps {
  value?: string | string[] | null
  onChange?: (value: string | string[] | null) => void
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
  onUploaded?: (out: FileUploadOutput) => void
  onLoadingChange?: (loading: boolean) => void
}

/** 图片卡片墙与头像上传组件，内置纯 Canvas 裁剪、灯箱预览及拖拽/按钮排序。 */
export function ImageUpload({
  value = null,
  onChange,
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
  onUploaded,
  onLoadingChange,
}: ImageUploadProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const pageActive = useCachedPageActive()
  const inputRef = useRef<HTMLInputElement | null>(null)
  const mountedRef = useRef(true)

  useEffect(() => {
    mountedRef.current = true
    return () => {
      mountedRef.current = false
    }
  }, [])

  const [uploading, setUploading] = useState(false)
  const [cropQueue, setCropQueue] = useState<File[]>([])
  const [previewOpen, setPreviewOpen] = useState(false)
  const [previewIndex, setPreviewIndex] = useState(0)
  const [dragIndex, setDragIndex] = useState<number | null>(null)
  const [dragOverIndex, setDragOverIndex] = useState<number | null>(null)

  const effectiveMaxCount = multiple ? (maxCount ?? 9) : 1
  const tileSize = size ?? (shape === 'circle' ? 56 : 88)
  const effectiveCropShape: 'rect' | 'round' = cropShape ?? (shape === 'circle' ? 'round' : 'rect')
  const imageList = useMemo(() => normalizeImageList(value, multiple), [value, multiple])
  const imageListRef = useRef(imageList)
  imageListRef.current = imageList
  const disabledRef = useRef(disabled)
  disabledRef.current = disabled
  const uploadingRef = useRef(uploading)
  uploadingRef.current = uploading
  const uploadGenRef = useRef(0)
  const pendingSelfEmitsRef = useRef<string[]>([])
  const prevImageListRef = useRef(imageList)
  const canAddMore = !disabled && (!multiple || imageList.length < effectiveMaxCount)
  const canReorder = multiple && sortable && !disabled && imageList.length > 1
  const currentCropFile = cropQueue[0] ?? null
  const currentPreviewUrl = imageList[previewIndex] ?? ''

  const setLoading = useCallback(
    (next: boolean) => {
      setUploading(next)
      onLoadingChange?.(next)
    },
    [onLoadingChange],
  )

  const updateList = useCallback(
    (nextList: string[]) => {
      const limited = nextList.slice(0, effectiveMaxCount)
      pendingSelfEmitsRef.current.push(JSON.stringify(limited))
      onChange?.(toImageValue(limited, multiple))
    },
    [effectiveMaxCount, multiple, onChange],
  )

  useEffect(() => {
    const prev = prevImageListRef.current
    prevImageListRef.current = imageList
    if (prev.length === imageList.length && prev.every((v, i) => v === imageList[i])) {
      return
    }
    const key = JSON.stringify(imageList)
    const selfIdx = pendingSelfEmitsRef.current.indexOf(key)
    if (selfIdx >= 0) {
      pendingSelfEmitsRef.current.splice(0, selfIdx + 1)
      return
    }
    pendingSelfEmitsRef.current.length = 0
    uploadGenRef.current += 1
    setCropQueue([])
    if (uploadingRef.current) {
      setLoading(false)
    }
  }, [imageList, setLoading])

  const performUpload = useCallback(
    async (file: File, expectedGen: number): Promise<string> => {
      if (upload) {
        return await upload(file)
      }
      const out = await fileApi.upload(file)
      if (mountedRef.current && expectedGen === uploadGenRef.current && !disabledRef.current) {
        onUploaded?.(out)
      }
      return out.viewUrl ?? ''
    },
    [upload, onUploaded],
  )

  const triggerSelect = () => {
    if (disabled || uploading || !canAddMore) return
    inputRef.current?.click()
  }

  const uploadDirectFiles = async (files: File[]) => {
    const startGen = uploadGenRef.current
    setLoading(true)
    try {
      const slots = multiple ? Math.max(0, effectiveMaxCount - imageListRef.current.length) : 1
      let working = multiple ? [...imageListRef.current] : []
      for (const file of files.slice(0, slots)) {
        const url = await performUpload(file, startGen)
        if (!mountedRef.current || startGen !== uploadGenRef.current || disabledRef.current) return
        if (!url) continue
        working = multiple ? [...imageListRef.current, url] : [url]
        imageListRef.current = working.slice(0, effectiveMaxCount)
        updateList(working)
      }
    } catch (err) {
      if (mountedRef.current && startGen === uploadGenRef.current) message.error(translateError(err))
    } finally {
      if (mountedRef.current && startGen === uploadGenRef.current) setLoading(false)
    }
  }

  const onFileSelected = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const rawFiles = Array.from(event.target.files ?? [])
    event.target.value = ''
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

    const slots = multiple ? Math.max(0, effectiveMaxCount - imageList.length) : 1
    const capped = validFiles.slice(0, slots)
    if (capped.length === 0) return

    if (crop) {
      setCropQueue(capped)
      return
    }
    await uploadDirectFiles(capped)
  }

  const onCropConfirm = async (croppedFile: File) => {
    const startGen = uploadGenRef.current
    setLoading(true)
    try {
      const url = await performUpload(croppedFile, startGen)
      if (!mountedRef.current || startGen !== uploadGenRef.current || disabledRef.current) return
      if (url) {
        updateList(multiple ? [...imageListRef.current, url] : [url])
      }
      setCropQueue((prev) => prev.slice(1))
    } catch (err) {
      if (mountedRef.current && startGen === uploadGenRef.current) message.error(translateError(err))
    } finally {
      if (mountedRef.current && startGen === uploadGenRef.current) setLoading(false)
    }
  }

  const openPreview = (index: number) => {
    if (!imageList[index]) return
    setPreviewIndex(index)
    setPreviewOpen(true)
  }

  const stepPreview = useCallback(
    (delta: number) => {
      setPreviewIndex((prev) => {
        const total = imageList.length
        if (total <= 1) return prev
        return (prev + delta + total) % total
      })
    },
    [imageList.length],
  )

  useEffect(() => {
    if (!previewOpen) return
    const onKeydown = (event: KeyboardEvent) => {
      if (event.key === 'ArrowLeft') stepPreview(-1)
      if (event.key === 'ArrowRight') stepPreview(1)
    }
    window.addEventListener('keydown', onKeydown)
    return () => window.removeEventListener('keydown', onKeydown)
  }, [previewOpen, stepPreview])

  useEffect(() => {
    if (imageList.length === 0) {
      setPreviewOpen(false)
      setPreviewIndex(0)
      return
    }
    setPreviewIndex((prev) => Math.min(prev, imageList.length - 1))
  }, [imageList.length])

  useEffect(() => {
    if (!pageActive) {
      setPreviewOpen(false)
      if (!uploading) {
        setCropQueue([])
      }
    }
  }, [pageActive, uploading])

  return (
    <div className="tenon-image-upload">
      <input
        ref={inputRef}
        type="file"
        className="tenon-image-upload__sr-input"
        tabIndex={-1}
        aria-hidden="true"
        accept={accept}
        multiple={multiple}
        disabled={disabled || uploading}
        onChange={onFileSelected}
      />

      {shape === 'circle' ? (
        <div className="tenon-image-upload__avatar-row">
          <button
            type="button"
            className={`tenon-image-upload__avatar-btn${imageList.length > 0 ? ' is-clickable' : ''}`}
            style={{ width: tileSize, height: tileSize }}
            disabled={disabled && imageList.length === 0}
            aria-label={imageList.length > 0 ? t('imageUpload.preview') : t('imageUpload.upload')}
            onClick={() => (imageList.length > 0 ? openPreview(0) : triggerSelect())}
          >
            <Avatar shape="circle" size={tileSize} src={imageList[0] || undefined}>
              {placeholderText || <AppIcon icon="ph:image" size={Math.round(tileSize * 0.42)} />}
            </Avatar>
          </button>

          {!disabled && (
            <div className="tenon-image-upload__avatar-actions">
              <Button
                size="small"
                loading={uploading}
                disabled={uploading}
                icon={<AppIcon icon="ph:upload-simple" size={14} />}
                onClick={triggerSelect}
              >
                {uploading
                  ? t('imageUpload.uploading')
                  : (imageList.length > 0 ? t('imageUpload.change') : t('imageUpload.upload'))}
              </Button>
              {imageList.length > 0 && (
                <Button
                  size="small"
                  type="text"
                  danger
                  disabled={uploading}
                  title={t('imageUpload.remove')}
                  aria-label={t('imageUpload.remove')}
                  icon={<AppIcon icon="ph:trash" size={14} />}
                  onClick={() => updateList(removeImage(imageList, 0))}
                />
              )}
            </div>
          )}
        </div>
      ) : (
        <div className="tenon-image-upload__wall">
          {imageList.map((url, index) => (
            <div
              key={`${index}-${url}`}
              className={`tenon-image-upload__card${dragOverIndex === index ? ' is-drag-over' : ''}`}
              style={{ width: tileSize, height: tileSize }}
              draggable={canReorder && !uploading}
              onDragStart={(e) => {
                if (!canReorder) return
                setDragIndex(index)
                e.dataTransfer.effectAllowed = 'move'
                e.dataTransfer.setData('text/plain', String(index))
              }}
              onDragOver={(e) => {
                if (dragIndex === null || dragIndex === index) return
                e.preventDefault()
                setDragOverIndex(index)
              }}
              onDrop={(e) => {
                e.preventDefault()
                const from = dragIndex
                setDragIndex(null)
                setDragOverIndex(null)
                if (from === null || from === index) return
                updateList(moveImage(imageList, from, index))
              }}
              onDragEnd={() => {
                setDragIndex(null)
                setDragOverIndex(null)
              }}
            >
              <img src={url} alt="" className="tenon-image-upload__thumb" />
              <div className="tenon-image-upload__overlay">
                <button
                  type="button"
                  className="tenon-image-upload__overlay-btn"
                  title={t('imageUpload.preview')}
                  aria-label={t('imageUpload.preview')}
                  onClick={() => openPreview(index)}
                >
                  <AppIcon icon="ph:eye" size={15} />
                </button>
                {canReorder && index > 0 && (
                  <button
                    type="button"
                    className="tenon-image-upload__overlay-btn"
                    disabled={uploading}
                    title={t('imageUpload.moveLeft')}
                    aria-label={t('imageUpload.moveLeft')}
                    onClick={() => updateList(moveImage(imageList, index, index - 1))}
                  >
                    <AppIcon icon="ph:arrow-left" size={14} />
                  </button>
                )}
                {canReorder && index < imageList.length - 1 && (
                  <button
                    type="button"
                    className="tenon-image-upload__overlay-btn"
                    disabled={uploading}
                    title={t('imageUpload.moveRight')}
                    aria-label={t('imageUpload.moveRight')}
                    onClick={() => updateList(moveImage(imageList, index, index + 1))}
                  >
                    <AppIcon icon="ph:arrow-right" size={14} />
                  </button>
                )}
                {!disabled && (
                  <button
                    type="button"
                    className="tenon-image-upload__overlay-btn is-danger"
                    disabled={uploading}
                    title={t('imageUpload.remove')}
                    aria-label={t('imageUpload.remove')}
                    onClick={() => updateList(removeImage(imageList, index))}
                  >
                    <AppIcon icon="ph:trash" size={14} />
                  </button>
                )}
              </div>
            </div>
          ))}

          {canAddMore && (
            <button
              type="button"
              className="tenon-image-upload__tile"
              style={{ width: tileSize, height: tileSize }}
              disabled={uploading}
              aria-label={t('imageUpload.upload')}
              onClick={triggerSelect}
            >
              {uploading ? (
                <Spin size="small" />
              ) : (
                <>
                  <AppIcon icon="ph:plus" size={22} />
                  <span className="tenon-image-upload__tile-text">{t('imageUpload.upload')}</span>
                  {multiple && (
                    <span className="tenon-image-upload__tile-count">
                      {imageList.length}/{effectiveMaxCount}
                    </span>
                  )}
                </>
              )}
            </button>
          )}
        </div>
      )}

      <ImageCropModal
        open={cropQueue.length > 0}
        file={currentCropFile}
        aspectRatio={aspectRatio}
        cropShape={effectiveCropShape}
        outputSize={cropOutputSize}
        outputType={cropOutputType}
        uploading={uploading}
        onConfirm={onCropConfirm}
        onCancel={() => setCropQueue([])}
      />

      <Modal
        open={previewOpen}
        footer={null}
        width="auto"
        destroyOnHidden
        styles={{ wrapper: { textAlign: 'center' } }}
        title={
          imageList.length > 1
            ? `${t('imageUpload.preview')} (${previewIndex + 1}/${imageList.length})`
            : t('imageUpload.preview')
        }
        onCancel={() => setPreviewOpen(false)}
      >
        <div className="tenon-lightbox__body">
          {imageList.length > 1 && (
            <Button
              shape="circle"
              aria-label={t('imageUpload.prev')}
              icon={<AppIcon icon="ph:arrow-left" size={16} />}
              onClick={() => stepPreview(-1)}
            />
          )}
          {previewOpen && currentPreviewUrl && <img src={currentPreviewUrl} alt="" className="tenon-lightbox__img" />}
          {imageList.length > 1 && (
            <Button
              shape="circle"
              aria-label={t('imageUpload.next')}
              icon={<AppIcon icon="ph:arrow-right" size={16} />}
              onClick={() => stepPreview(1)}
            />
          )}
        </div>
      </Modal>
    </div>
  )
}

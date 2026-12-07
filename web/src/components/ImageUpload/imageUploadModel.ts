// ImageUpload 纯函数模型与 Canvas 裁剪几何计算（独立自包含，便于单测回归）。

export interface CropFrame {
  x: number
  y: number
  width: number
  height: number
}

export type CropOutputType = 'image/png' | 'image/jpeg' | 'image/webp'

export interface CropImageParams {
  frameW: number
  frameH: number
  scale: number
  offsetX: number
  offsetY: number
  rotation: number
  aspectRatio: number
  maxOutputSize?: number
  outputType?: CropOutputType
  quality?: number
  fileName?: string
}

const IMAGE_EXT_RE = /\.(png|jpe?g|gif|webp|bmp|avif)$/i
const MIME_TO_EXTS: Record<string, string[]> = {
  'image/png': ['.png'],
  'image/jpeg': ['.jpg', '.jpeg'],
  'image/webp': ['.webp'],
  'image/gif': ['.gif'],
  'image/bmp': ['.bmp'],
  'image/avif': ['.avif'],
}

/** 通用图片校验（屏蔽 svg 等带脚本向量格式，除非 accept 显式允许）。 */
export const DEFAULT_IMAGE_ACCEPT = 'image/png,image/jpeg,image/webp,image/gif'

/** 把受控 value 统一归一为字符串 URL 数组。 */
export function normalizeImageList(
  value: string | string[] | null | undefined,
  multiple: boolean,
): string[] {
  if (Array.isArray(value)) {
    const cleaned = value.filter((item): item is string => typeof item === 'string' && item.trim().length > 0)
    return multiple ? cleaned : cleaned.slice(0, 1)
  }
  if (typeof value === 'string' && value.trim().length > 0) {
    return [value.trim()]
  }
  return []
}

/** 根据 single / multiple 模式还原给 v-model / onChange 的值形态。 */
export function toImageValue(list: readonly string[], multiple: boolean): string | string[] | null {
  if (multiple) return [...list]
  return list[0] ?? null
}

/** 移动指定位置的图片到目标位置（返回新数组，越界或同位返回原副本）。 */
export function moveImage(list: readonly string[], fromIndex: number, toIndex: number): string[] {
  if (
    fromIndex < 0 ||
    toIndex < 0 ||
    fromIndex >= list.length ||
    toIndex >= list.length ||
    fromIndex === toIndex
  ) {
    return [...list]
  }
  const next = [...list]
  const [moved] = next.splice(fromIndex, 1)
  next.splice(toIndex, 0, moved)
  return next
}

/** 移除指定下标的图片，返回新数组。 */
export function removeImage(list: readonly string[], index: number): string[] {
  if (index < 0 || index >= list.length) return [...list]
  return list.filter((_, i) => i !== index)
}

/** 校验待上传图片类型与体积，返回 i18n 错误后缀键或 null。 */
export function validateImageFile(
  file: Pick<File, 'type' | 'size' | 'name'>,
  options: { maxSizeMb: number; accept?: string },
): 'invalidType' | 'tooLarge' | null {
  const mime = (file.type || '').toLowerCase()
  const dotIdx = file.name.lastIndexOf('.')
  const ext = dotIdx >= 0 ? file.name.slice(dotIdx).toLowerCase() : ''
  const tokens = (options.accept ?? '')
    .split(',')
    .map((s) => s.trim().toLowerCase())
    .filter(Boolean)

  // 默认拒绝 SVG，除非 accept 显式点名放行 image/svg+xml 或 .svg
  if (mime === 'image/svg+xml' || ext === '.svg') {
    const svgAllowed = tokens.includes('image/svg+xml') || tokens.includes('.svg')
    if (!svgAllowed) return 'invalidType'
  }

  const isImageByMime = mime.startsWith('image/')
  const isImageByExt = !mime && IMAGE_EXT_RE.test(ext)
  if (!isImageByMime && !isImageByExt) {
    return 'invalidType'
  }
  if (tokens.length > 0 && !tokens.includes('*') && !tokens.includes('image/*')) {
    const matched = tokens.some((token) => {
      if (token === 'image/*') return isImageByMime || isImageByExt
      if (token.startsWith('.')) return ext === token
      if (token.endsWith('/*')) return mime ? mime.startsWith(token.slice(0, -1)) : isImageByExt
      return mime ? mime === token : (MIME_TO_EXTS[token]?.includes(ext) ?? false)
    })
    if (!matched) return 'invalidType'
  }
  const maxBytes = options.maxSizeMb * 1024 * 1024
  if (options.maxSizeMb > 0 && file.size > maxBytes) {
    return 'tooLarge'
  }
  return null
}

/** 计算居中裁剪框在画布舞台中的矩形几何。 */
export function computeCropFrame(
  stageW: number,
  stageH: number,
  aspectRatio: number,
  padding = 24,
): CropFrame {
  const safeRatio = aspectRatio > 0 && Number.isFinite(aspectRatio) ? aspectRatio : 1
  const availW = Math.max(40, stageW - padding * 2)
  const availH = Math.max(40, stageH - padding * 2)
  let width = availW
  let height = width / safeRatio
  if (height > availH) {
    height = availH
    width = height * safeRatio
  }
  return {
    x: (stageW - width) / 2,
    y: (stageH - height) / 2,
    width,
    height,
  }
}

/** 计算使旋转后图片在 zoom=1 时完整覆盖裁剪框的基础缩放比。 */
export function computeBaseScale(
  imgW: number,
  imgH: number,
  frameW: number,
  frameH: number,
  rotation: number,
): number {
  if (imgW <= 0 || imgH <= 0 || frameW <= 0 || frameH <= 0) return 1
  const norm = ((Math.round(rotation / 90) * 90) % 360 + 360) % 360
  const swapped = norm === 90 || norm === 270
  const effW = swapped ? imgH : imgW
  const effH = swapped ? imgW : imgH
  return Math.max(frameW / effW, frameH / effH)
}

/** 限制平移偏移，保证裁剪框内永远不会出现空白边缘。 */
export function clampOffset(
  offsetX: number,
  offsetY: number,
  imgW: number,
  imgH: number,
  frameW: number,
  frameH: number,
  scale: number,
  rotation: number,
): { x: number; y: number } {
  const norm = ((Math.round(rotation / 90) * 90) % 360 + 360) % 360
  const swapped = norm === 90 || norm === 270
  const effW = (swapped ? imgH : imgW) * scale
  const effH = (swapped ? imgW : imgH) * scale
  const maxX = Math.max(0, (effW - frameW) / 2)
  const maxY = Math.max(0, (effH - frameH) / 2)
  return {
    x: Math.min(maxX, Math.max(-maxX, offsetX)) || 0,
    y: Math.min(maxY, Math.max(-maxY, offsetY)) || 0,
  }
}

/** 根据纵横比与最大边长计算导出图片分辨率。 */
export function computeOutputDimensions(
  aspectRatio: number,
  maxOutputSize = 512,
): { width: number; height: number } {
  const safeRatio = aspectRatio > 0 && Number.isFinite(aspectRatio) ? aspectRatio : 1
  const cap = Math.max(32, Math.round(maxOutputSize))
  if (safeRatio >= 1) {
    return {
      width: cap,
      height: Math.max(1, Math.round(cap / safeRatio)),
    }
  }
  return {
    width: Math.max(1, Math.round(cap * safeRatio)),
    height: cap,
  }
}

function defaultCropFileName(sourceName: string | undefined, outputType: CropOutputType): string {
  const ext = outputType === 'image/jpeg' ? 'jpg' : outputType === 'image/webp' ? 'webp' : 'png'
  if (!sourceName) return `cropped.${ext}`
  const base = sourceName.replace(/\.[^.]+$/, '') || 'cropped'
  return `${base}-crop.${ext}`
}

/** 使用 HTML5 Canvas 将当前裁剪视角导出为 File（默认 image/png，兼容后端默认后缀白名单）。 */
export function cropImageToFile(
  img: HTMLImageElement,
  params: CropImageParams,
): Promise<File> {
  const outputType: CropOutputType = params.outputType ?? 'image/png'
  const quality = params.quality ?? 0.92
  const { width: outW, height: outH } = computeOutputDimensions(
    params.aspectRatio,
    params.maxOutputSize ?? 512,
  )
  const canvas = document.createElement('canvas')
  canvas.width = outW
  canvas.height = outH
  const ctx = canvas.getContext('2d')
  if (!ctx) {
    return Promise.reject(new Error('Canvas 2D context is unavailable'))
  }

  const ratioScale = Math.max(outW / Math.max(1, params.frameW), outH / Math.max(1, params.frameH))
  const imgW = img.naturalWidth || img.width
  const imgH = img.naturalHeight || img.height
  const rad = (params.rotation * Math.PI) / 180

  // JPEG 不支持透明通道，导出前填充白底防止透明像素发黑
  if (outputType === 'image/jpeg') {
    ctx.fillStyle = '#ffffff'
    ctx.fillRect(0, 0, outW, outH)
  }

  ctx.save()
  ctx.translate(outW / 2, outH / 2)
  ctx.translate(params.offsetX * ratioScale, params.offsetY * ratioScale)
  ctx.scale(params.scale * ratioScale, params.scale * ratioScale)
  ctx.rotate(rad)
  ctx.drawImage(img, -imgW / 2, -imgH / 2, imgW, imgH)
  ctx.restore()

  const fileName = defaultCropFileName(params.fileName, outputType)
  return new Promise((resolve, reject) => {
    canvas.toBlob(
      (blob) => {
        if (!blob) {
          reject(new Error('Failed to encode cropped image'))
          return
        }
        resolve(new File([blob], fileName, { type: outputType }))
      },
      outputType,
      quality,
    )
  })
}

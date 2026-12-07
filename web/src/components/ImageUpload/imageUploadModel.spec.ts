import { describe, expect, it, vi } from 'vitest'
import {
  clampOffset,
  computeBaseScale,
  computeCropFrame,
  computeOutputDimensions,
  cropImageToFile,
  DEFAULT_IMAGE_ACCEPT,
  moveImage,
  normalizeImageList,
  removeImage,
  toImageValue,
  validateImageFile,
} from './imageUploadModel'

describe('imageUploadModel', () => {
  it('normalizeImageList / toImageValue 按 single 与 multiple 归一', () => {
    expect(normalizeImageList(null, false)).toEqual([])
    expect(normalizeImageList(' https://img/a.png ', false)).toEqual(['https://img/a.png'])
    expect(normalizeImageList(['https://img/a.png', 'https://img/b.png'], false)).toEqual(['https://img/a.png'])
    expect(normalizeImageList(['a.png', '', 'b.png'], true)).toEqual(['a.png', 'b.png'])

    expect(toImageValue([], false)).toBeNull()
    expect(toImageValue(['a.png'], false)).toBe('a.png')
    expect(toImageValue(['a.png', 'b.png'], true)).toEqual(['a.png', 'b.png'])
  })

  it('moveImage 与 removeImage 不变式更新列表', () => {
    const src = ['a', 'b', 'c']
    expect(moveImage(src, 0, 2)).toEqual(['b', 'c', 'a'])
    expect(moveImage(src, 2, 0)).toEqual(['c', 'a', 'b'])
    expect(moveImage(src, -1, 1)).toEqual(['a', 'b', 'c'])
    expect(removeImage(src, 1)).toEqual(['a', 'c'])
    expect(src).toEqual(['a', 'b', 'c'])
  })

  it('validateImageFile 校验 MIME、空 type 扩展名映射、SVG 拒收与体积上限', () => {
    expect(validateImageFile({ name: 'a.png', type: 'image/png', size: 1024 }, { maxSizeMb: 5, accept: DEFAULT_IMAGE_ACCEPT })).toBeNull()
    expect(validateImageFile({ name: 'a.webp', type: '', size: 1024 }, { maxSizeMb: 5, accept: DEFAULT_IMAGE_ACCEPT })).toBeNull()
    expect(validateImageFile({ name: 'png', type: '', size: 1024 }, { maxSizeMb: 5, accept: DEFAULT_IMAGE_ACCEPT })).toBe('invalidType')
    expect(validateImageFile({ name: 'a.svg', type: 'image/svg+xml', size: 100 }, { maxSizeMb: 5, accept: DEFAULT_IMAGE_ACCEPT })).toBe('invalidType')
    expect(validateImageFile({ name: 'a.svg', type: 'image/svg+xml', size: 100 }, { maxSizeMb: 5, accept: 'image/*' })).toBe('invalidType')
    expect(validateImageFile({ name: 'a.txt', type: 'text/plain', size: 100 }, { maxSizeMb: 5 })).toBe('invalidType')
    expect(validateImageFile({ name: 'a.gif', type: 'image/gif', size: 100 }, { maxSizeMb: 5, accept: 'image/png,image/jpeg' })).toBe('invalidType')
    expect(validateImageFile({ name: 'big.jpg', type: 'image/jpeg', size: 6 * 1024 * 1024 }, { maxSizeMb: 5 })).toBe('tooLarge')
  })

  it('裁剪几何计算：旋转 90 度时互换宽高并钳制空白边', () => {
    const frame = computeCropFrame(320, 320, 16 / 9, 24)
    expect(frame.width).toBeCloseTo(272, 1)
    expect(frame.height).toBeCloseTo(153, 1)

    expect(computeBaseScale(400, 200, 200, 200, 0)).toBeCloseTo(1, 3)
    expect(computeBaseScale(400, 200, 200, 200, 90)).toBeCloseTo(1, 3)
    expect(clampOffset(500, -500, 400, 200, 200, 200, 1, 0)).toEqual({ x: 100, y: 0 })
    expect(computeOutputDimensions(1, 512)).toEqual({ width: 512, height: 512 })
    expect(computeOutputDimensions(16 / 9, 800)).toEqual({ width: 800, height: 450 })
  })

  it('cropImageToFile：JPEG 先填充白色背景并按约定后缀生成 File', async () => {
    const fillRect = vi.fn()
    const ctx = {
      fillStyle: '',
      fillRect,
      save: vi.fn(),
      translate: vi.fn(),
      scale: vi.fn(),
      rotate: vi.fn(),
      drawImage: vi.fn(),
      restore: vi.fn(),
    }
    const origCreateElement = document.createElement.bind(document)
    vi.spyOn(document, 'createElement').mockImplementation((tag: string) => {
      if (tag === 'canvas') {
        return {
          width: 0,
          height: 0,
          getContext: () => ctx,
          toBlob: (cb: BlobCallback, type?: string) => cb(new Blob(['img'], { type: type ?? 'image/png' })),
        } as unknown as HTMLCanvasElement
      }
      return origCreateElement(tag)
    })

    const fakeImg = { naturalWidth: 400, naturalHeight: 200 } as HTMLImageElement
    const jpgFile = await cropImageToFile(fakeImg, {
      frameW: 272,
      frameH: 272,
      scale: 1,
      offsetX: 0,
      offsetY: 0,
      rotation: 90,
      aspectRatio: 1,
      outputType: 'image/jpeg',
      fileName: 'photo.png',
    })
    expect(fillRect).toHaveBeenCalledWith(0, 0, 512, 512)
    expect(ctx.fillStyle).toBe('#ffffff')
    expect(jpgFile.name).toBe('photo-crop.jpg')
    expect(jpgFile.type).toBe('image/jpeg')

    fillRect.mockClear()
    const pngFile = await cropImageToFile(fakeImg, {
      frameW: 272,
      frameH: 272,
      scale: 1,
      offsetX: 0,
      offsetY: 0,
      rotation: 0,
      aspectRatio: 1,
      outputType: 'image/png',
    })
    expect(fillRect).not.toHaveBeenCalled()
    expect(pngFile.name).toBe('cropped.png')
    vi.restoreAllMocks()
  })
})

import type { ComponentType } from 'react'

export type ViewModule = { default: ComponentType }
export type ViewGlob = Record<string, () => Promise<ViewModule>>

/**
 * 菜单可落地的页面组件单一 glob 源（供 `buildRoutes.tsx` 与 `knownPage.ts` 共用，防止排除列表漂移）。
 * 排除测试文件、页面内部 components、详情页以及各类静态路由页，避免静态 + 动态双重 import 阻断分包。
 */
export const viewGlob = import.meta.glob<ViewModule>([
  '/src/views/**/*.tsx',
  '!/src/views/**/*.spec.tsx',
  '!/src/views/**/components/**',
  '!/src/views/login/**',
  '!/src/views/module/**',
  '!/src/views/mobile/**',
  '!/src/views/oauth/**',
  '!/src/views/error/**',
  '!/src/views/embed/**',
  '!/src/views/personal/**',
  '!/src/views/_placeholder/**',
  '!/src/views/**/detail.tsx',
]) as ViewGlob

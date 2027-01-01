import { describe, it, expect, beforeEach, vi } from 'vitest'
import { createApp, type Ref } from 'vue'
import { setActivePinia, createPinia } from 'pinia'
import piniaPluginPersistedstate from 'pinia-plugin-persistedstate'

// vi.mock 工厂被提升到本文件所有 import 之前"注册",但真正执行是惰性的:发生在依赖图里
// 第一次 import '@vueuse/core' 时(即 './app' 的顶层 import),这必然早于本文件自己的顶层代码
// 跑到——所以工厂没法写回一个在本文件顶层声明的普通变量(TDZ)。用 vi.hoisted 建一个立即可用的
// 容器规避;容器内的真 ref 则在工厂里动态 import('vue') 现造(vue 此时已被 pinia 等间接加载过)。
const holder = vi.hoisted(() => ({
  dark: undefined as unknown as Ref<boolean>,
  reducedMotion: undefined as unknown as Ref<'reduce' | 'no-preference'>,
}))
vi.mock('@vueuse/core', async (importOriginal) => {
  const { ref } = await import('vue')
  holder.dark = ref(false)
  holder.reducedMotion = ref('no-preference')
  const actual = await importOriginal<typeof import('@vueuse/core')>()
  return {
    ...actual,
    usePreferredDark: () => holder.dark,
    usePreferredReducedMotion: () => holder.reducedMotion,
  }
})

import { useAppStore } from './app'
import { ACCENTS } from '@/theme/accents'
import { i18n, syncLocale } from '@/locales'

beforeEach(() => {
  setActivePinia(createPinia())
  holder.dark.value = false
  holder.reducedMotion.value = 'no-preference'
  syncLocale('zh-CN')
})

describe('useAppStore.isDark', () => {
  it('themeScheme=auto 时随系统偏好 ref 翻转', () => {
    const app = useAppStore()
    expect(app.themeScheme).toBe('auto')
    expect(app.isDark).toBe(false)
    holder.dark.value = true
    expect(app.isDark).toBe(true)
  })

  it('显式 dark/light 覆盖系统偏好', () => {
    const app = useAppStore()
    holder.dark.value = false
    app.setThemeScheme('dark')
    expect(app.isDark).toBe(true)
    holder.dark.value = true
    app.setThemeScheme('light')
    expect(app.isDark).toBe(false)
  })

  it('toggleDark 在当前生效侧基础上翻(auto + 系统暗 → light)', () => {
    const app = useAppStore()
    holder.dark.value = true // auto 下当前生效侧是暗
    app.toggleDark()
    expect(app.themeScheme).toBe('light')
  })
})

describe('useAppStore.resetSettings', () => {
  it('外观项回默认,但 locale / collapsed 保留', () => {
    const app = useAppStore()
    app.setLocale('en-US')
    app.toggleCollapsed()
    app.setThemeScheme('dark')
    app.setAccent('#123456')
    app.setDensity('compact')
    app.setFontSize(19)
    app.setLayoutMode('horizontal')
    app.motionMode = 'off'

    app.resetSettings()

    expect(app.themeScheme).toBe('auto')
    expect(app.accent).toBe(ACCENTS[0])
    expect(app.density).toBe('comfortable')
    expect(app.fontSize).toBe(14)
    expect(app.layoutMode).toBe('vertical')
    expect(app.motionMode).toBe('standard')
    expect(app.locale).toBe('en-US') // 未被重置
    expect(app.collapsed).toBe(true) // 未被重置
  })
})

describe('useAppStore.effectiveMotionMode', () => {
  it('跟随应用设置,但系统减少动态效果始终降级为 off', () => {
    const app = useAppStore()
    app.motionMode = 'light'
    expect(app.effectiveMotionMode).toBe('light')

    holder.reducedMotion.value = 'reduce'
    expect(app.effectiveMotionMode).toBe('off')

    app.motionMode = 'standard'
    expect(app.effectiveMotionMode).toBe('off')
  })
})

// happy-dom 在 Node 22+ 环境下 window.localStorage 现存已知为 undefined(Node 自带的实验性
// 全局 localStorage 抢占了探测),这里用一个内存 Storage 桩子顶上;unstubGlobals:true 保证测试
// 后自动复位,不污染其它文件。
function makeMemoryStorage(): Storage {
  const data = new Map<string, string>()
  return {
    getItem: (k: string) => data.get(k) ?? null,
    setItem: (k: string, v: string) => void data.set(k, v),
    removeItem: (k: string) => void data.delete(k),
    clear: () => data.clear(),
    key: (i: number) => Array.from(data.keys())[i] ?? null,
    get length() {
      return data.size
    },
  } as Storage
}

// pinia-plugin-persistedstate 的 hydrate 守卫依赖 `pinia.state.value` 已被正常"安装"过——
// 光 setActivePinia 不经 app.use(pinia) 时守卫会静默短路、hydrate 不生效。挂一个空壳 Vue app
// 把 pinia 正经装一遍,复刻 main.ts 的真实接线顺序,afterHydrate 才会真的跑到。
function mountAppStore(pinia: ReturnType<typeof createPinia>) {
  pinia.use(piniaPluginPersistedstate)
  createApp({}).use(pinia)
  setActivePinia(pinia)
  return useAppStore()
}

describe('useAppStore persist.afterHydrate 迁移', () => {
  it('字号偏好可重新水合，缺失或非法字号回落 14', async () => {
    vi.stubGlobal('localStorage', makeMemoryStorage())
    const app = mountAppStore(createPinia())
    expect(app.fontSize).toBe(14)
    app.setFontSize(17)
    await Promise.resolve()
    expect(mountAppStore(createPinia()).fontSize).toBe(17)

    for (const invalid of [11, 21, 14.5, '16', null]) {
      localStorage.setItem('app', JSON.stringify({ fontSize: invalid }))
      expect(mountAppStore(createPinia()).fontSize).toBe(14)
    }
  })

  it('localStorage 里的旧 layoutMode 值不在合法集合内 → 回落 vertical;合法值不动', () => {
    vi.stubGlobal('localStorage', makeMemoryStorage())

    localStorage.setItem('app', JSON.stringify({ layoutMode: 'mixed-nav' })) // 旧版本已废弃的模式
    const app1 = mountAppStore(createPinia())
    expect(app1.layoutMode).toBe('vertical') // 'mixed-nav' 已不在合法集合内,afterHydrate 回落默认值

    localStorage.setItem('app', JSON.stringify({ layoutMode: 'horizontal' })) // 合法值
    const app2 = mountAppStore(createPinia())
    expect(app2.layoutMode).toBe('horizontal') // 合法值不被 afterHydrate 动
  })

  it('非法 motionMode 回落 standard,合法值保留', () => {
    vi.stubGlobal('localStorage', makeMemoryStorage())

    localStorage.setItem('app', JSON.stringify({ motionMode: 'full' }))
    expect(mountAppStore(createPinia()).motionMode).toBe('standard')

    localStorage.setItem('app', JSON.stringify({ motionMode: 'light' }))
    expect(mountAppStore(createPinia()).motionMode).toBe('light')
  })

  it('setLocale 脱离 App.vue 也同步驱动 i18n 与 <html lang>', () => {
    const app = useAppStore()
    app.setLocale('en-US')
    expect(i18n.global.locale.value).toBe('en-US')
    expect(document.documentElement.lang).toBe('en-US')
  })

  it('非法 locale 水合时回落 zh-CN,合法 en-US 保留并同步 i18n 与 <html lang>', () => {
    vi.stubGlobal('localStorage', makeMemoryStorage())

    localStorage.setItem('app', JSON.stringify({ locale: 'fr-FR' }))
    const app1 = mountAppStore(createPinia())
    expect(app1.locale).toBe('zh-CN')
    expect(i18n.global.locale.value).toBe('zh-CN')
    expect(document.documentElement.lang).toBe('zh-CN')

    localStorage.setItem('app', JSON.stringify({ locale: 'en-US' }))
    const app2 = mountAppStore(createPinia())
    expect(app2.locale).toBe('en-US')
    expect(i18n.global.locale.value).toBe('en-US')
    expect(document.documentElement.lang).toBe('en-US')
  })
})

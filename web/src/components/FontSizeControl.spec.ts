import { expect, it } from 'vitest'
import { createApp, defineComponent, h, nextTick } from 'vue'
import { createPinia } from 'pinia'
import { NConfigProvider } from 'naive-ui'
import { useTheme } from '@/composables/useTheme'
import { i18n } from '@/locales'
import { useAppStore } from '@/stores/app'
import FontSizeControl from './FontSizeControl.vue'

it('支持任意整数档位、增减和预设，主题立即更新', async () => {
  const root = document.documentElement
  const priorStyle = root.style.cssText
  const host = document.createElement('div')
  document.body.append(host)
  const pinia = createPinia()
  const app = createApp(defineComponent({
    setup() {
      const { overrides } = useTheme()
      return () => h(NConfigProvider, { themeOverrides: overrides.value }, () => h(FontSizeControl))
    },
  })).use(pinia).use(i18n)

  try {
    app.mount(host)
    const slider = host.querySelector<HTMLInputElement>('input[type="range"]')!
    expect(slider.getAttribute('aria-label')).toBe(i18n.global.t('settings.fontSize'))
    expect(slider.value).toBe('14')

    slider.value = '17'
    slider.dispatchEvent(new Event('input', { bubbles: true }))
    await nextTick()
    expect(slider.getAttribute('aria-valuetext')).toBe('17 px')
    expect(root.style.getPropertyValue('--font-size-base')).toBe('17px')

    const preset = Array.from(host.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === i18n.global.t('settings.fontSizeLargest'),
    )!
    preset.click()
    await nextTick()
    expect(preset.getAttribute('aria-pressed')).toBe('true')

    const increase = host.querySelector<HTMLButtonElement>(`button[aria-label="${i18n.global.t('settings.fontSizeIncrease')}"]`)!
    increase.click()
    increase.click()
    await nextTick()
    expect(increase.disabled).toBe(true)
    expect(slider.value).toBe('20')
    expect(increase.style.getPropertyValue('--n-font-size')).toBe('20px')

    useAppStore(pinia).resetSettings()
    await nextTick()
    expect(slider.value).toBe('14')
    expect(root.style.getPropertyValue('--font-size-base')).toBe('')
  } finally {
    app.unmount()
    host.remove()
    root.style.cssText = priorStyle
  }
})

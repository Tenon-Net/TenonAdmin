import DefaultTheme from 'vitepress/theme'
import type { Theme } from 'vitepress'
import HomeGallery from './HomeGallery.vue'
import './style.css'

// 皮肤化默认主题：覆写 CSS 变量并注册首页展示组件，不 fork 默认主题。
export default {
  extends: DefaultTheme,
  enhanceApp({ app }) {
    app.component('HomeGallery', HomeGallery)
  },
} satisfies Theme

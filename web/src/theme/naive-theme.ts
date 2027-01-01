import { lightTheme, type GlobalThemeOverrides } from 'naive-ui'
import { derivePrimary, mix } from './mix'
import { DEFAULT_FONT_SIZE, MIN_FONT_SIZE } from './typography'

// 读取当前主题下的 token 值(getComputedStyle 同步反映最新的 data-theme)。
const v = (name: string): string =>
  getComputedStyle(document.documentElement).getPropertyValue(name).trim()

/** 语义色 hover/pressed/suppl 统一派生。主色不在此列——它走 `mix.ts` 的 `derivePrimary`(与写 CSS 变量的那处共用)。 */
function semantic(base: string) {
  return {
    base,
    hover: mix(base, '#FFFFFF', 0.16),
    pressed: mix(base, '#000000', 0.18),
    suppl: mix(base, '#FFFFFF', 0.16),
  }
}

/**
 * tokens.css → Naive UI GlobalThemeOverrides(DESIGN.md §7 映射表)。
 * 主色由 accent 按派生规则算;其余颜色/度量从当前 CSS 变量读取。
 */
export function buildThemeOverrides(opts: { dark: boolean; accent: string; fontSize?: number }): GlobalThemeOverrides {
  const p = derivePrimary(opts.accent, opts.dark)
  const ok = semantic(v('--color-success'))
  const warn = semantic(v('--color-warning'))
  const err = semantic(v('--color-danger'))
  const info = semantic(v('--color-info'))
  const offset = (opts.fontSize ?? DEFAULT_FONT_SIZE) - DEFAULT_FONT_SIZE
  const defaults = lightTheme.common
  const scale = (size: string) => `${Math.max(MIN_FONT_SIZE, Number.parseInt(size, 10) + offset)}px`
  const grow = (height: string) => `${Number.parseInt(height, 10) + Math.max(0, offset)}px`
  return {
    common: {
      primaryColor: p.primary,
      primaryColorHover: p.hover,
      primaryColorPressed: p.pressed,
      primaryColorSuppl: p.hover,

      successColor: ok.base, successColorHover: ok.hover, successColorPressed: ok.pressed, successColorSuppl: ok.suppl,
      warningColor: warn.base, warningColorHover: warn.hover, warningColorPressed: warn.pressed, warningColorSuppl: warn.suppl,
      errorColor: err.base, errorColorHover: err.hover, errorColorPressed: err.pressed, errorColorSuppl: err.suppl,
      infoColor: info.base, infoColorHover: info.hover, infoColorPressed: info.pressed, infoColorSuppl: info.suppl,

      bodyColor: v('--color-bg-body'),
      cardColor: v('--color-bg-container'),
      tableColor: v('--color-bg-container'),
      modalColor: v('--color-bg-elevated'),
      popoverColor: v('--color-bg-elevated'),

      textColorBase: v('--color-text-primary'),
      textColor1: v('--color-text-primary'),
      textColor2: v('--color-text-secondary'),
      textColor3: v('--color-text-tertiary'),
      placeholderColor: v('--color-text-tertiary'),
      textColorDisabled: v('--color-text-disabled'),

      borderColor: v('--color-border'),
      dividerColor: v('--color-border'),
      actionColor: v('--color-fill'),
      tableHeaderColor: v('--color-fill'),
      hoverColor: v('--color-fill-hover'),

      borderRadius: v('--radius-md'),
      borderRadiusSmall: v('--radius-sm'),
      fontSize: v('--font-size-base'),
      fontSizeMedium: v('--font-size-base'),
      fontSizeMini: scale(defaults.fontSizeMini),
      fontSizeTiny: scale(defaults.fontSizeTiny),
      fontSizeSmall: scale(defaults.fontSizeSmall),
      fontSizeLarge: scale(defaults.fontSizeLarge),
      fontSizeHuge: scale(defaults.fontSizeHuge),
      heightTiny: grow(defaults.heightTiny),
      heightSmall: grow(defaults.heightSmall),
      heightMedium: grow(defaults.heightMedium),
      heightLarge: grow(defaults.heightLarge),
      heightHuge: grow(defaults.heightHuge),
      fontFamily: v('--font-family-base'),
      fontFamilyMono: v('--font-family-mono'),

      boxShadow1: v('--shadow-1'),
      boxShadow2: v('--shadow-2'),
      boxShadow3: v('--shadow-3'),
    },
    // 卡片圆角走 lg(12);常规控件走 common.borderRadius(md=10)。
    Card: {
      borderRadius: v('--radius-lg'),
      titleFontSizeSmall: scale('16px'),
      titleFontSizeMedium: scale('18px'),
      titleFontSizeLarge: scale('18px'),
      titleFontSizeHuge: scale('18px'),
    },
    Drawer: { titleFontSize: scale('18px') },
    Dialog: { titleFontSize: scale('18px') },
    Form: {
      feedbackFontSizeSmall: scale('13px'),
      feedbackFontSizeMedium: scale('14px'),
      feedbackFontSizeLarge: scale('14px'),
      labelFontSizeLeftSmall: scale('14px'),
      labelFontSizeLeftMedium: scale('14px'),
      labelFontSizeLeftLarge: scale('15px'),
      labelFontSizeTopSmall: scale('13px'),
      labelFontSizeTopMedium: scale('14px'),
      labelFontSizeTopLarge: scale('14px'),
    },
    // 表头质感(corporate 风):次级色 + 半粗字重,与数据行拉开层次。
    DataTable: {
      thTextColor: v('--color-text-secondary'),
      thFontWeight: '600',
    },
  }
}

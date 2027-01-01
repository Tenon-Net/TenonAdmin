import { Button, Flex, Slider } from 'antd'
import { useTranslation } from 'react-i18next'
import { MAX_FONT_SIZE, MIN_FONT_SIZE, useAppStore } from '@/stores/app'

const PRESETS = [
  { size: 12, label: 'settings.fontSizeSmall' },
  { size: 14, label: 'settings.fontSizeStandard' },
  { size: 16, label: 'settings.fontSizeLarge' },
  { size: 18, label: 'settings.fontSizeExtraLarge' },
] as const

export function FontSizeControl() {
  const { t } = useTranslation()
  const fontSize = useAppStore((s) => s.fontSize)
  const setFontSize = useAppStore((s) => s.setFontSize)

  return (
    <Flex vertical gap={8} role="group" aria-label={t('settings.fontSize')}>
      <Slider
        min={MIN_FONT_SIZE}
        max={MAX_FONT_SIZE}
        step={1}
        value={fontSize}
        onChange={setFontSize}
        ariaLabelForHandle={t('settings.fontSize')}
        ariaValueTextFormatterForHandle={(value) => `${value} px`}
        tooltip={{ open: false }}
      />
      <Flex justify="center" align="center" gap={8}>
        <Button aria-label={t('settings.fontSizeDecrease')} disabled={fontSize === MIN_FONT_SIZE} onClick={() => setFontSize(fontSize - 1)}>−</Button>
        <output>{fontSize} px</output>
        <Button aria-label={t('settings.fontSizeIncrease')} disabled={fontSize === MAX_FONT_SIZE} onClick={() => setFontSize(fontSize + 1)}>+</Button>
      </Flex>
      <div style={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 4 }}>
        {PRESETS.map(({ size, label }) => (
          <Button
            key={size}
            type={fontSize === size ? 'primary' : 'default'}
            autoInsertSpace={false}
            aria-pressed={fontSize === size}
            onClick={() => setFontSize(size)}
          >
            {t(label)}
          </Button>
        ))}
      </div>
    </Flex>
  )
}

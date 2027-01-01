<script setup lang="ts">
import { NButton } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { useAppStore } from '@/stores/app'
import { DEFAULT_FONT_SIZE, MAX_FONT_SIZE, MIN_FONT_SIZE } from '@/theme/typography'

const app = useAppStore()
const { t } = useI18n()
const presets = [
  { size: MIN_FONT_SIZE, label: 'settings.fontSizeSmall' },
  { size: DEFAULT_FONT_SIZE, label: 'settings.fontSizeNormal' },
  { size: 16, label: 'settings.fontSizeLarge' },
  { size: 18, label: 'settings.fontSizeLargest' },
]

function updateFromSlider(event: Event) {
  app.setFontSize((event.target as HTMLInputElement).valueAsNumber)
}
</script>

<template>
  <div class="font-size-control">
    <div class="slider-row">
      <input
        type="range"
        :min="MIN_FONT_SIZE"
        :max="MAX_FONT_SIZE"
        :value="app.fontSize"
        :aria-label="t('settings.fontSize')"
        :aria-valuetext="`${app.fontSize} px`"
        @input="updateFromSlider"
      />
      <span class="tabular">{{ app.fontSize }} px</span>
      <n-button
        size="small"
        secondary
        :aria-label="t('settings.fontSizeDecrease')"
        :disabled="app.fontSize === MIN_FONT_SIZE"
        @click="app.setFontSize(app.fontSize - 1)"
      >−</n-button>
      <n-button
        size="small"
        secondary
        :aria-label="t('settings.fontSizeIncrease')"
        :disabled="app.fontSize === MAX_FONT_SIZE"
        @click="app.setFontSize(app.fontSize + 1)"
      >+</n-button>
    </div>
    <div class="presets" role="group" :aria-label="t('settings.fontSizePresets')">
      <n-button
        v-for="preset in presets"
        :key="preset.size"
        size="small"
        :type="app.fontSize === preset.size ? 'primary' : 'default'"
        :aria-pressed="app.fontSize === preset.size"
        secondary
        @click="app.setFontSize(preset.size)"
      >{{ t(preset.label) }}</n-button>
    </div>
  </div>
</template>

<style scoped>
.font-size-control {
  display: grid;
  gap: var(--space-8);
}

.slider-row {
  display: flex;
  align-items: center;
  gap: var(--space-8);
  white-space: nowrap;
}

.slider-row input {
  flex: 1 1 0;
  min-width: 0;
  min-height: 24px;
  margin: 0;
  accent-color: var(--color-primary);
}

.presets {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--space-8);
}
</style>

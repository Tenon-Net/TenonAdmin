<script setup lang="ts">
import { computed, shallowRef, watch } from 'vue'
import { NAlert, NButton, NEmpty, NInput, NInputNumber, NSelect, NSpace, NSwitch, NTag, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import FormContainer from '@/components/FormContainer/index.vue'
import type { ApiId, ModuleRow } from '@/types/api'
import type { MenuTreeNode } from '@/types/menu'
import {
  CONSUMER_SEED_MIN,
  computeSnowflakeFloor,
  generateMenuSeedCode,
  type MenuSeedIdStrategy,
} from '../menuSeedTools'

const show = defineModel<boolean>('show', { default: false })
const props = defineProps<{
  tree: MenuTreeNode[]
  modules: ModuleRow[]
  moduleFilter: ApiId
  allModulesSentinel: ApiId
  unassignedSentinel: ApiId
  rootNode?: { id: ApiId; title: string } | null
}>()

const { t } = useI18n()
const message = useMessage()

type ExportScope = 'currentApp' | 'all' | 'subtree'
const scope = shallowRef<ExportScope>('currentApp')
const idStrategy = shallowRef<MenuSeedIdStrategy>('preserve')
const excludeBuiltIn = shallowRef(true)
const startId = shallowRef<number>(CONSUMER_SEED_MIN)
const maxStartId = computed(() => {
  const maxBig = computeSnowflakeFloor() - 1n
  return maxBig > BigInt(Number.MAX_SAFE_INTEGER) ? Number.MAX_SAFE_INTEGER : Number(maxBig)
})
const namespaceName = shallowRef('MyApp.Seed')
const className = shallowRef('AppMenuSeed')

const idStrategyOptions = computed(() => [
  { label: t('menu.seedIdPreserve'), value: 'preserve' as MenuSeedIdStrategy },
  { label: t('menu.seedIdRenumber'), value: 'renumber' as MenuSeedIdStrategy },
])

watch(
  [show, () => props.rootNode],
  ([opened, root]) => {
    if (!opened) return
    scope.value = root ? 'subtree' : 'currentApp'
  },
  { immediate: true },
)

const scopeOptions = computed(() => {
  const currentAppName = props.moduleFilter === props.allModulesSentinel
    ? t('menu.moduleAll')
    : props.moduleFilter === props.unassignedSentinel
      ? t('menu.moduleUnassigned')
      : props.modules.find((m) => String(m.id) === String(props.moduleFilter))?.title ?? t('menu.seedScopeCurrentApp')

  const opts: { label: string; value: ExportScope }[] = [
    { label: `${t('menu.seedScopeCurrentApp')} (${currentAppName})`, value: 'currentApp' },
    { label: t('menu.seedScopeAll'), value: 'all' },
  ]
  if (props.rootNode) {
    opts.unshift({ label: `${t('menu.seedScopeSubtree')} (${props.rootNode.title})`, value: 'subtree' })
  }
  return opts
})

const seedResult = computed(() =>
  generateMenuSeedCode(props.tree, {
    namespaceName: namespaceName.value,
    className: className.value,
    startId: startId.value,
    excludeBuiltIn: excludeBuiltIn.value,
    idStrategy: idStrategy.value,
    rootId: scope.value === 'subtree' ? props.rootNode?.id ?? null : null,
    moduleFilter: scope.value === 'currentApp' ? props.moduleFilter : props.allModulesSentinel,
    allModulesSentinel: props.allModulesSentinel,
    unassignedSentinel: props.unassignedSentinel,
  }),
)

async function copyCode() {
  const text = seedResult.value.code
  if (!text) return
  try {
    await navigator.clipboard.writeText(text)
    message.success(t('menu.copied'))
  } catch {
    const el = document.createElement('textarea')
    el.value = text
    el.style.position = 'fixed'
    el.style.opacity = '0'
    document.body.appendChild(el)
    el.select()
    document.execCommand('copy')
    document.body.removeChild(el)
    message.success(t('menu.copied'))
  }
}

function downloadCs() {
  const text = seedResult.value.code
  if (!text) return
  const safeName = (className.value || 'AppMenuSeed').replace(/[^A-Za-z0-9_]/g, '') || 'AppMenuSeed'
  const blob = new Blob([text], { type: 'text/plain;charset=utf-8' })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = `${safeName}.cs`
  document.body.appendChild(link)
  link.click()
  document.body.removeChild(link)
  URL.revokeObjectURL(url)
}
</script>

<template>
  <FormContainer v-model:show="show" :title="t('menu.exportSeedTitle')" :width="860">
    <n-space vertical :size="12">
      <div class="options-grid">
        <div class="field-item">
          <span class="field-label">{{ t('menu.seedScope') }}</span>
          <n-select v-model:value="scope" :options="scopeOptions" />
        </div>
        <div class="field-item">
          <span class="field-label">{{ t('menu.seedIdStrategy') }}</span>
          <n-select v-model:value="idStrategy" :options="idStrategyOptions" />
        </div>
        <div class="field-item">
          <span class="field-label">{{ t('menu.seedNamespace') }}</span>
          <n-input v-model:value="namespaceName" placeholder="MyApp.Seed" />
        </div>
        <div class="field-item">
          <span class="field-label">{{ t('menu.seedClassName') }}</span>
          <n-input v-model:value="className" placeholder="AppMenuSeed" />
        </div>
        <div class="field-item">
          <span class="field-label" :title="t('menu.seedStartIdHint')">{{ t('menu.seedStartId') }}</span>
          <n-input-number
            :value="startId"
            :precision="0"
            :min="CONSUMER_SEED_MIN"
            :max="maxStartId"
            style="width: 100%"
            @update:value="(v) => { startId = typeof v === 'number' && Number.isFinite(v) ? Math.trunc(v) : CONSUMER_SEED_MIN }"
          />
        </div>
      </div>

      <n-space justify="space-between" align="center">
        <n-space align="center" :size="8">
          <n-switch v-model:value="excludeBuiltIn" />
          <span class="switch-label">{{ t('menu.seedExcludeBuiltIn') }}</span>
          <n-tag size="small" :bordered="false" type="info">
            {{ t('menu.seedSummary', { count: seedResult.itemCount, skipped: seedResult.skippedBuiltInCount }) }}
          </n-tag>
        </n-space>
        <n-space :size="8">
          <n-button size="small" :disabled="!seedResult.itemCount" @click="downloadCs">
            <template #icon><AppIcon icon="ph:download-simple" :size="15" /></template>
            {{ t('menu.downloadCs') }}
          </n-button>
          <n-button type="primary" size="small" :disabled="!seedResult.itemCount" @click="copyCode">
            <template #icon><AppIcon icon="ph:copy" :size="15" /></template>
            {{ t('menu.copyCode') }}
          </n-button>
        </n-space>
      </n-space>

      <n-alert v-if="seedResult.overflowError" type="error" :show-icon="true">
        {{ t('menu.seedOverflow') }}
      </n-alert>
      <n-empty v-else-if="!seedResult.itemCount" :description="t('menu.seedEmpty')" class="empty-box" />
      <pre v-else class="seed-preview"><code>{{ seedResult.code }}</code></pre>
    </n-space>

    <template #footer>
      <n-space justify="end">
        <n-button @click="show = false">{{ t('common.close') }}</n-button>
      </n-space>
    </template>
  </FormContainer>
</template>

<style scoped>
.options-grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 10px;
}
.field-item {
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.field-label {
  font-size: var(--font-size-xs);
  color: var(--color-text-secondary, #666);
}
.switch-label {
  font-size: var(--font-size-sm);
}
.empty-box {
  padding: 24px 0;
}
.seed-preview {
  margin: 0;
  padding: 12px 14px;
  max-height: 48vh;
  overflow: auto;
  border-radius: 6px;
  border: 1px solid var(--color-border);
  background: var(--color-fill);
  color: var(--color-text-primary);
  font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
  font-size: var(--font-size-xs);
  line-height: 1.55;
  white-space: pre;
}
</style>

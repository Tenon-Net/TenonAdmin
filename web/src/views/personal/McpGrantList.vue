<script setup lang="ts">
import { computed } from 'vue'
import { NButton, NEmpty, NList, NListItem, NSpace, NTag, NText } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import type { McpGrant } from '@/types/mcp'

defineProps<{ grants: McpGrant[]; canRevoke: boolean; busy: boolean }>()
const emit = defineEmits<{ revoke: [grant: McpGrant] }>()
const { t, locale } = useI18n()
const dateFormat = computed(() => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }))

function dateTime(value: string | null) {
  if (value == null) return t('mcp.neverUsed')
  const timestamp = Date.parse(value)
  return Number.isNaN(timestamp) ? value : dateFormat.value.format(timestamp)
}
</script>

<template>
  <n-empty v-if="!grants.length" :description="t('mcp.empty')" />
  <n-list v-else>
    <n-list-item v-for="grant in grants" :key="grant.id">
      <n-space vertical :size="6">
        <n-space align="center" :size="8">
          <n-text strong>{{ grant.clientName }}</n-text>
          <n-tag size="small" :type="grant.active ? 'success' : 'default'" :bordered="false">
            {{ t(grant.active ? 'mcp.active' : grant.revocable ? 'mcp.unavailable' : 'mcp.inactive') }}
          </n-tag>
          <n-tag size="small" :bordered="false">
            {{ t(grant.sessionBound ? 'mcp.bound' : 'mcp.independent') }}
          </n-tag>
          <n-tag size="small" :bordered="false">{{ t(grant.kind === 'oauth' ? 'mcp.oauth' : 'mcp.personalToken') }}</n-tag>
        </n-space>
        <n-space :size="6">
          <n-tag v-for="tool in grant.tools" :key="tool" size="small">{{ tool }}</n-tag>
        </n-space>
        <n-text depth="3">{{ t('mcp.expiresAt', { value: dateTime(grant.expiresAt) }) }}</n-text>
        <n-text depth="3">{{ t('mcp.lastUsed', { value: dateTime(grant.lastUsedAt) }) }}</n-text>
      </n-space>
      <template v-if="canRevoke && (grant.revocable ?? grant.active)" #suffix>
        <n-button
          size="small"
          quaternary
          type="error"
          :disabled="busy"
          :aria-label="t('mcp.revokeClient', { client: grant.clientName })"
          @click="emit('revoke', grant)"
        >
          {{ t('mcp.revoke') }}
        </n-button>
      </template>
    </n-list-item>
  </n-list>
</template>

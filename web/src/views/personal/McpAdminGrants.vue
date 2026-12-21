<script setup lang="ts">
import { computed, shallowRef } from 'vue'
import { NButton, NCard, NInput, NSpace, NSpin, NText, useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { mcpApi } from '@/api/mcp'
import { useConfirm } from '@/composables/useConfirm'
import { useAuthStore } from '@/stores/auth'
import type { McpGrant } from '@/types/mcp'
import { translateError } from '@/utils/error'
import McpGrantList from './McpGrantList.vue'

const { t } = useI18n()
const auth = useAuthStore()
const message = useMessage()
const { confirm } = useConfirm()

const canList = computed(() => auth.hasPerm('GET:/api/v1/sys/mcp/{userid}'))
const canRevoke = computed(() => auth.hasPerm('DELETE:/api/v1/sys/mcp/{userid}/{id}'))
const canRevokeAll = computed(() => auth.hasPerm('DELETE:/api/v1/sys/mcp/{userid}'))
const input = shallowRef('')
const loadedUserId = shallowRef('')
const grants = shallowRef<McpGrant[]>([])
const busy = shallowRef(false)
const userId = computed(() => {
  const value = input.value.trim()
  return /^[1-9]\d{0,18}$/.test(value) && BigInt(value) <= 9223372036854775807n ? value : ''
})

async function load() {
  const target = userId.value
  if (!canList.value || !target || busy.value) return
  busy.value = true
  loadedUserId.value = ''
  grants.value = []
  try {
    grants.value = await mcpApi.userGrants(target)
    loadedUserId.value = target
  } catch (error) {
    message.error(translateError(error))
  } finally {
    busy.value = false
  }
}

async function revoke(grant: McpGrant) {
  const target = loadedUserId.value
  if (busy.value || !canRevoke.value || !target) return
  busy.value = true
  try {
    const ok = await confirm({
      content: t('mcp.revokeUserConfirm', { client: grant.clientName, userId: target }),
      action: () => mcpApi.revokeUserGrant(target, grant.id),
    })
    if (ok) grants.value = grants.value.map((item) => item.id === grant.id ? { ...item, active: false, revocable: false } : item)
  } finally {
    busy.value = false
  }
}

async function revokeAll() {
  const target = userId.value
  if (busy.value || !canRevokeAll.value || !target) return
  busy.value = true
  try {
    const ok = await confirm({
      type: 'error',
      content: t('mcp.revokeAllConfirm', { userId: target }),
      action: () => mcpApi.revokeUserGrants(target),
    })
    if (ok && loadedUserId.value === target) grants.value = grants.value.map((item) => ({ ...item, active: false, revocable: false }))
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <n-card v-if="canList || canRevokeAll" :title="t('mcp.adminTitle')" size="small">
    <n-space vertical>
      <n-text depth="3">{{ t('mcp.adminHint') }}</n-text>
      <n-space align="center">
        <n-input
          v-model:value="input"
          :input-props="{ 'aria-label': t('mcp.userId'), inputmode: 'numeric' }"
          :placeholder="t('mcp.userId')"
          :disabled="busy"
          @keydown.enter.prevent="load"
        />
        <n-button v-if="canList" :disabled="!userId || busy" @click="load">{{ t('common.search') }}</n-button>
        <n-button
          v-if="canRevokeAll"
          type="error"
          secondary
          :disabled="!userId || busy"
          @click="revokeAll"
        >
          {{ t('mcp.revokeAll') }}
        </n-button>
      </n-space>
      <n-spin v-if="canList" :show="busy">
        <template v-if="loadedUserId">
          <n-text strong>{{ t('mcp.userGrants', { userId: loadedUserId }) }}</n-text>
          <McpGrantList :grants="grants" :can-revoke="canRevoke" :busy="busy" @revoke="revoke" />
        </template>
      </n-spin>
    </n-space>
  </n-card>
</template>

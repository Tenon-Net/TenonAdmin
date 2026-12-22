<script setup lang="ts">
import { computed, onBeforeUnmount, onDeactivated, onMounted, shallowRef, useTemplateRef } from 'vue'
import {
  NAlert, NButton, NCard, NCheckbox, NCheckboxGroup, NDivider, NForm, NFormItem, NInput,
  NResult, NSpace, NSpin, NText, useMessage, type InputInst,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { mcpApi } from '@/api/mcp'
import { useConfirm } from '@/composables/useConfirm'
import type { McpGrant, McpIssuedGrant, McpOverview } from '@/types/mcp'
import { translateError } from '@/utils/error'
import McpAdminGrants from './McpAdminGrants.vue'
import McpGrantList from './McpGrantList.vue'

const { t } = useI18n()
const message = useMessage()
const { confirm } = useConfirm()
const overview = shallowRef<McpOverview>()
const loading = shallowRef(true)
const loadError = shallowRef('')
const busy = shallowRef(false)
const clientName = shallowRef('')
const selectedTools = shallowRef<string[]>([])
const issuedGrant = shallowRef<McpIssuedGrant>()
const tokenInput = useTemplateRef<InputInst>('tokenInput')
let displayGeneration = 0

const sessionBound = computed(() => overview.value?.requireSession === true ||
  overview.value?.tools.some((tool) => tool.requiresSession && selectedTools.value.includes(tool.name)))
const canIssue = computed(() => !!clientName.value.trim() && selectedTools.value.length > 0 && !busy.value && !issuedGrant.value)

function clearToken() {
  issuedGrant.value = undefined
  displayGeneration++
}

onBeforeUnmount(clearToken)
onDeactivated(clearToken)

async function load() {
  loading.value = true
  loadError.value = ''
  try {
    overview.value = await mcpApi.overview()
  } catch (error) {
    loadError.value = translateError(error)
  } finally {
    loading.value = false
  }
}

onMounted(load)

async function issue() {
  if (!canIssue.value) return
  const generation = displayGeneration
  busy.value = true
  try {
    const issued = await mcpApi.issue({ clientName: clientName.value.trim(), tools: [...selectedTools.value] })
    if (overview.value) overview.value = { ...overview.value, grants: [issued.grant, ...overview.value.grants] }
    if (generation === displayGeneration) issuedGrant.value = issued
    clientName.value = ''
    selectedTools.value = []
  } catch (error) {
    message.error(translateError(error))
  } finally {
    busy.value = false
  }
}

async function copyToken() {
  if (!issuedGrant.value) return
  try {
    await navigator.clipboard.writeText(issuedGrant.value.token)
    message.success(t('common.copied'))
  } catch {
    tokenInput.value?.select()
    message.warning(t('common.copyFailed'))
  }
}

async function revoke(grant: McpGrant) {
  if (busy.value) return
  busy.value = true
  try {
    const ok = await confirm({
      content: t('mcp.revokeConfirm', { client: grant.clientName }),
      action: () => mcpApi.revoke(grant.id),
    })
    if (ok && overview.value) {
      if (issuedGrant.value?.grant.id === grant.id) clearToken()
      overview.value = {
        ...overview.value,
        grants: overview.value.grants.map((item) => item.id === grant.id ? { ...item, active: false, revocable: false } : item),
      }
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <n-space vertical :size="16" class="mcp-grants">
    <n-card :title="t('mcp.title')">
      <n-spin :show="loading">
        <n-result v-if="loadError" status="error" :title="t('mcp.loadFailed')" :description="loadError">
          <template #footer><n-button @click="load">{{ t('common.retry') }}</n-button></template>
        </n-result>
        <template v-else-if="overview">
          <n-space vertical :size="12">
            <n-form-item :label="t('mcp.serverUrl')" :show-feedback="false">
              <n-input :value="overview.resourceUrl" :input-props="{ 'aria-label': t('mcp.serverUrl') }" readonly />
            </n-form-item>
            <n-text v-if="overview.oAuthEnabled" depth="3">{{ t('mcp.oauthHint') }}</n-text>

            <n-space v-if="issuedGrant" vertical :size="8">
              <n-alert type="warning">{{ t('mcp.tokenOnce') }}</n-alert>
              <n-input
                ref="tokenInput"
                :value="issuedGrant.token"
                :input-props="{ 'aria-label': t('mcp.personalToken'), autocomplete: 'off', spellcheck: false }"
                readonly
              >
                <template #suffix>
                  <n-button text type="primary" @click="copyToken">{{ t('common.copy') }}</n-button>
                </template>
              </n-input>
              <n-text depth="3">{{ t('mcp.tokenUsage') }}</n-text>
              <n-button size="small" @click="clearToken">{{ t('mcp.hideToken') }}</n-button>
            </n-space>

            <n-form v-else-if="overview.tools.length" :disabled="busy" @submit.prevent="issue">
              <n-form-item :label="t('mcp.clientName')" required>
                <n-input
                  v-model:value="clientName"
                  :input-props="{ 'aria-label': t('mcp.clientName') }"
                  :placeholder="t('mcp.clientNamePlaceholder')"
                  :maxlength="80"
                />
              </n-form-item>
              <n-form-item :label="t('mcp.toolsLabel')" required>
                <n-checkbox-group v-model:value="selectedTools">
                  <n-space vertical :size="8">
                    <n-checkbox v-for="tool in overview.tools" :key="tool.name" :value="tool.name">
                      <span>{{ tool.name }}</span>
                      <n-text v-if="tool.description" depth="3" class="tool-description">{{ tool.description }}</n-text>
                    </n-checkbox>
                  </n-space>
                </n-checkbox-group>
              </n-form-item>
              <n-space vertical align="start">
                <n-text depth="3">
                  {{ sessionBound ? t('mcp.boundHint', { hours: overview.boundHours }) : t('mcp.independentHint', { hours: overview.tokenHours }) }}
                </n-text>
                <n-button type="primary" attr-type="submit" :loading="busy" :disabled="!canIssue">
                  {{ t('mcp.issue') }}
                </n-button>
              </n-space>
            </n-form>
            <n-text v-else depth="3">{{ t('mcp.noTools') }}</n-text>

            <n-divider>{{ t('mcp.myGrants') }}</n-divider>
            <McpGrantList :grants="overview.grants" :can-revoke="true" :busy="busy" @revoke="revoke" />
          </n-space>
        </template>
      </n-spin>
    </n-card>
    <McpAdminGrants />
  </n-space>
</template>

<style scoped>
.mcp-grants {
  max-width: 880px;
}
.tool-description {
  display: block;
  overflow-wrap: anywhere;
}
</style>

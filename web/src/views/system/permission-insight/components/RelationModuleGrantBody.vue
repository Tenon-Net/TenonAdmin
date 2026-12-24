<script setup lang="ts">
/**
 * 权限关系树模块内的页面与按钮胶囊列表（用户模式与角色模式共用）。
 * 传入 sourceRolesByMenu 时显示来源角色提示与多角色共享角标。
 */
import { NTag, NTooltip } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '@/components/AppIcon.vue'
import type { ApiId } from '@/types/api'
import { idKey, type RoleMenuModuleBranch } from '../insightModel'

const props = defineProps<{
  module: RoleMenuModuleBranch
  sourceRolesByMenu?: Map<string, string[]>
}>()

const emit = defineEmits<{
  selectMenu: [id: ApiId]
}>()

const { t } = useI18n()

function sharedCount(menuId: ApiId): number {
  return (props.sourceRolesByMenu?.get(idKey(menuId)) ?? []).length
}

function menuRoleTooltip(menuId: ApiId): string {
  const roles = props.sourceRolesByMenu?.get(idKey(menuId)) ?? []
  if (roles.length > 1) {
    return t('permissionInsight.graph.sharedByRoles', { roles: roles.join('、') })
  }
  return t('permissionInsight.graph.soleRoleTip')
}
</script>

<template>
  <div v-if="module.directButtons.length > 0" class="pill-wrap">
    <template v-for="btn in module.directButtons" :key="idKey(btn.id)">
      <n-tooltip v-if="sourceRolesByMenu" trigger="hover">
        <template #trigger>
          <button
            type="button"
            class="leaf-pill"
            :class="{ disabled: !btn.enabled }"
            @click="emit('selectMenu', btn.id)"
          >
            <span>{{ btn.title }}</span>
            <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
            <span v-if="sharedCount(btn.id) > 1" class="shared-mark">×{{ sharedCount(btn.id) }}</span>
          </button>
        </template>
        <div>
          <div class="mono-tip">{{ btn.permission || btn.title }}</div>
          <div>{{ menuRoleTooltip(btn.id) }}</div>
        </div>
      </n-tooltip>
      <button
        v-else
        type="button"
        class="leaf-pill"
        :class="{ disabled: !btn.enabled }"
        @click="emit('selectMenu', btn.id)"
      >
        <span>{{ btn.title }}</span>
        <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
      </button>
    </template>
  </div>

  <div v-for="page in module.pages" :key="idKey(page.menu.id)" class="leaf-page-row">
    <button
      type="button"
      class="leaf-page-btn"
      :class="{ disabled: !page.menu.enabled }"
      @click="emit('selectMenu', page.menu.id)"
    >
      <AppIcon v-if="page.menu.icon" :icon="page.menu.icon" :size="14" />
      <span>{{ page.menu.title }}</span>
      <n-tag v-if="!page.menu.enabled" size="tiny" type="error" :bordered="false">
        {{ t('permissionInsight.graph.disabled') }}
      </n-tag>
      <span v-if="sourceRolesByMenu && sharedCount(page.menu.id) > 1" class="shared-mark">
        ×{{ sharedCount(page.menu.id) }}
      </span>
    </button>
    <div v-if="page.buttons.length > 0" class="pill-wrap">
      <template v-for="btn in page.buttons" :key="idKey(btn.id)">
        <n-tooltip v-if="sourceRolesByMenu" trigger="hover">
          <template #trigger>
            <button
              type="button"
              class="leaf-pill"
              :class="{ sensitive: btn.isHighSensitivity, disabled: !btn.enabled }"
              @click="emit('selectMenu', btn.id)"
            >
              <span>{{ btn.title }}</span>
              <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
              <span v-if="sharedCount(btn.id) > 1" class="shared-mark">×{{ sharedCount(btn.id) }}</span>
            </button>
          </template>
          <div>
            <div class="mono-tip">{{ btn.permission || btn.title }}</div>
            <div>{{ menuRoleTooltip(btn.id) }}</div>
          </div>
        </n-tooltip>
        <button
          v-else
          type="button"
          class="leaf-pill"
          :class="{ sensitive: btn.isHighSensitivity, disabled: !btn.enabled }"
          @click="emit('selectMenu', btn.id)"
        >
          <span>{{ btn.title }}</span>
          <span v-if="!btn.enabled" class="disabled-tag">{{ t('permissionInsight.graph.disabled') }}</span>
        </button>
      </template>
    </div>
  </div>
</template>

<style scoped>
.leaf-page-row {
  display: flex;
  flex-direction: column;
  gap: 5px;
  padding-top: 6px;
  border-top: 1px solid var(--color-border);
}

.leaf-page-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  align-self: flex-start;
  border: none;
  background: transparent;
  padding: 0;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  color: var(--color-text-primary);
  cursor: pointer;
}

.leaf-page-btn:hover {
  color: var(--color-primary);
}

.leaf-page-btn.disabled {
  opacity: 0.65;
}

.pill-wrap {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.leaf-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 3px 8px;
  border-radius: var(--radius-sm);
  border: 1px solid var(--color-border);
  background: var(--color-fill);
  color: var(--color-text-primary);
  font-size: var(--font-size-xs);
  cursor: pointer;
  transition: border-color var(--motion-duration-feedback) var(--motion-ease-standard),
    color var(--motion-duration-feedback) var(--motion-ease-standard);
}

.leaf-pill:hover {
  border-color: var(--color-primary);
  color: var(--color-primary);
  background: var(--color-primary-light);
}

.leaf-pill.sensitive {
  border-color: var(--color-danger);
}

.leaf-pill.disabled {
  border-style: dashed;
  opacity: 0.6;
}

.disabled-tag {
  font-size: 10px;
  padding: 0 4px;
  border-radius: 4px;
  background: var(--color-danger-bg);
  color: var(--color-danger);
}

.shared-mark {
  font-size: 10px;
  font-family: var(--font-family-mono);
  color: var(--color-primary);
}

.mono-tip {
  font-family: var(--font-family-mono);
  font-size: var(--font-size-xs);
}
</style>

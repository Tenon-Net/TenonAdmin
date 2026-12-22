<script setup lang="ts">
/** 权限关系树内共用的持有用户胶囊列表（角色视角与菜单反查视角复用）。 */
import AppIcon from '@/components/AppIcon.vue'
import type { ApiId, InsightUserItem } from '@/types/api'
import { idKey } from '../insightModel'

defineProps<{
  users: InsightUserItem[]
  boxed?: boolean
}>()

const emit = defineEmits<{
  selectUser: [id: ApiId]
}>()
</script>

<template>
  <div :class="boxed ? 'holder-group-box' : 'pill-wrap'">
    <button
      v-for="u in users"
      :key="idKey(u.id)"
      type="button"
      class="user-pill"
      :class="{ disabled: !u.enabled }"
      @click="emit('selectUser', u.id)"
    >
      <AppIcon icon="ph:user-circle-duotone" :size="14" />
      <span>{{ u.name }}</span>
      <span class="pill-account">{{ u.account }}</span>
    </button>
  </div>
</template>

<style scoped>
.pill-wrap,
.holder-group-box {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.holder-group-box {
  padding: 8px 10px;
  border-radius: var(--radius-md);
  border: 1px solid var(--color-border);
  background: var(--color-bg-elevated);
  max-width: 480px;
}

.user-pill {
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

.user-pill:hover {
  border-color: var(--color-primary);
  color: var(--color-primary);
  background: var(--color-primary-light);
}

.user-pill.disabled {
  border-style: dashed;
  opacity: 0.6;
}

.pill-account {
  font-family: var(--font-family-mono);
  color: var(--color-text-tertiary);
}
</style>

<script setup lang="ts">
// RichTextView: 富文本只读展示组件，渲染前强制经过 DOMPurify 白名单消毒。
import { computed } from 'vue'
import { sanitizeRichHtml } from './sanitizeHtml'

const { value = '' } = defineProps<{
  value?: string | null
}>()

const safeHtml = computed(() => sanitizeRichHtml(value))
</script>

<template>
  <!-- eslint-disable-next-line vue/no-v-html -- 已由 sanitizeRichHtml 严格白名单消毒 -->
  <div class="tenon-rte-prose" v-html="safeHtml" />
</template>

<style scoped>
.tenon-rte-prose {
  font-size: var(--font-size-base);
  line-height: 1.7;
  color: var(--color-text-primary);
  word-break: break-word;
}

.tenon-rte-prose :deep(h1),
.tenon-rte-prose :deep(h2),
.tenon-rte-prose :deep(h3) {
  margin: 0.9em 0 0.45em;
  font-weight: var(--font-weight-semibold);
  line-height: 1.35;
  color: var(--color-text-primary);
}

.tenon-rte-prose :deep(h1) { font-size: 1.5em; }
.tenon-rte-prose :deep(h2) { font-size: 1.25em; }
.tenon-rte-prose :deep(h3) { font-size: 1.1em; }

.tenon-rte-prose :deep(p) {
  margin: 0.45em 0;
}

.tenon-rte-prose :deep(p:first-child) {
  margin-top: 0;
}

.tenon-rte-prose :deep(p:last-child) {
  margin-bottom: 0;
}

.tenon-rte-prose :deep(ul),
.tenon-rte-prose :deep(ol) {
  margin: 0.5em 0;
  padding-left: 1.5em;
}

.tenon-rte-prose :deep(blockquote) {
  margin: 0.6em 0;
  padding: 0.35em 0.9em;
  border-left: 3px solid var(--color-primary);
  background: var(--color-fill);
  color: var(--color-text-secondary);
  border-radius: 0 var(--radius-sm) var(--radius-sm) 0;
}

.tenon-rte-prose :deep(code) {
  padding: 0.12em 0.38em;
  border-radius: 4px;
  font-family: var(--font-family-mono);
  font-size: 0.88em;
  background: var(--color-fill);
}

.tenon-rte-prose :deep(pre) {
  margin: 0.65em 0;
  padding: 10px 12px;
  border-radius: var(--radius-sm);
  background: var(--color-fill);
  overflow-x: auto;
}

.tenon-rte-prose :deep(pre code) {
  padding: 0;
  background: transparent;
}

.tenon-rte-prose :deep(a) {
  color: var(--color-primary);
  text-decoration: underline;
}

.tenon-rte-prose :deep(img) {
  display: block;
  max-width: 100%;
  height: auto;
  margin: 0.6em 0;
  border-radius: var(--radius-sm);
}

.tenon-rte-prose :deep(hr) {
  margin: 0.9em 0;
  border: none;
  border-top: 1px solid var(--color-border);
}
</style>

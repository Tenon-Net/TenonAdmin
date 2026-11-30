<script setup lang="ts">
import { ref, computed } from 'vue'

interface GalleryItem {
  key: string
  label: string
  title: string
  desc: string
  src: string
  alt: string
  link: string
  linkText: string
}

const props = withDefaults(
  defineProps<{
    locale?: 'zh' | 'en'
  }>(),
  { locale: 'zh' },
)

const zhItems: GalleryItem[] = [
  {
    key: 'vue',
    label: 'Vue 3 管理台',
    title: 'Vue 3 + Naive UI（web/）',
    desc: '基于 Vue 3、Pinia 与 Naive UI，支持动态菜单、多标签缓存、暗色主题与 ProTable 列驱动表格。',
    src: '/screenshots/vue-admin.png',
    alt: 'Vue 3 与 Naive UI 用户管理页面截图',
    link: '/zh/guide/frontend-page',
    linkText: '查看 Vue 页面开发指南',
  },
  {
    key: 'react',
    label: 'React 19 管理台',
    title: 'React 19 + Ant Design（web-react/）',
    desc: '基于 React 19、Zustand 与 Ant Design，与 Vue 模板共用同一份后端 OpenAPI 契约，完全独立维护。',
    src: '/screenshots/react-admin.png',
    alt: 'React 19 与 Ant Design 用户管理页面截图',
    link: '/zh/guide/frontend-page-react',
    linkText: '查看 React 页面开发指南',
  },
  {
    key: 'perm',
    label: '权限与数据范围',
    title: '路由级权限授权与 5 级组织数据范围',
    desc: '按菜单和接口路由直接勾选角色权限，并配置本人、本机构、本机构及下级、指定机构或全部五种数据可见范围。',
    src: '/screenshots/role-permissions.png',
    alt: '角色权限与多组织数据范围配置截图',
    link: '/zh/backend/data-scope',
    linkText: '了解多组织数据权限',
  },
  {
    key: 'workflow',
    label: '审批工作流',
    title: '可视化流程设计器与审批流转',
    desc: '拖拽编排审批节点、会签/或签、条件分支与超时动作，通过 IWorkflowFormBinder 在审批结束时自动回写业务表。',
    src: '/screenshots/workflow-designer.png',
    alt: '审批工作流可视化设计器截图',
    link: '/zh/guide/workflow',
    linkText: '查看审批工作流指南',
  },
  {
    key: 'integration',
    label: '系统集成',
    title: '外部应用凭据、接口授权与可靠投递',
    desc: '为 ERP、仓储等外部系统分配独立凭据与路由白名单，并通过发送任务与重试队列跟踪每一条出站数据。',
    src: '/screenshots/integration-apps.png',
    alt: '系统集成接入应用与授权管理截图',
    link: '/zh/guide/integration',
    linkText: '查看系统集成快速上手',
  },
  {
    key: 'jobs',
    label: '定时任务',
    title: '可视化 Cron 调度与多副本防重',
    desc: '统一管理编译类、HTTP 回调与 SQL 三种定时任务，内置多节点防重复执行与执行日志追踪。',
    src: '/screenshots/scheduled-jobs.png',
    alt: '定时任务调度管理页面截图',
    link: '/zh/guide/scheduled-jobs',
    linkText: '查看定时任务指南',
  },
]

const enItems: GalleryItem[] = [
  {
    key: 'vue',
    label: 'Vue 3 Admin',
    title: 'Vue 3 + Naive UI (web/)',
    desc: 'Built with Vue 3, Pinia, and Naive UI, featuring dynamic menus, tab caching, light/dark themes, and column-driven ProTable.',
    src: '/screenshots/vue-admin.png',
    alt: 'Vue 3 and Naive UI user management screenshot',
    link: '/guide/frontend-page',
    linkText: 'Build a Vue Page',
  },
  {
    key: 'react',
    label: 'React 19 Admin',
    title: 'React 19 + Ant Design (web-react/)',
    desc: 'Built with React 19, Zustand, and Ant Design. Self-contained and independent, backed by the same generated OpenAPI contract.',
    src: '/screenshots/react-admin.png',
    alt: 'React 19 and Ant Design user management screenshot',
    link: '/guide/frontend-page-react',
    linkText: 'Build a React Page',
  },
  {
    key: 'perm',
    label: 'Roles & Data Scope',
    title: 'Route-Based Permissions & Multi-Org Data Scope',
    desc: 'Grant access directly by normalized API routes and combine five data scope levels across organizations and teams.',
    src: '/screenshots/role-permissions.png',
    alt: 'Role permissions and multi-org data scope configuration',
    link: '/backend/data-scope',
    linkText: 'Read Data Permissions',
  },
  {
    key: 'workflow',
    label: 'Approval Workflow',
    title: 'Visual Workflow Designer & Runtime Tracking',
    desc: 'Design approval chains, conditional branches, and countersign nodes, then sync final outcomes back to your tables via IWorkflowFormBinder.',
    src: '/screenshots/workflow-designer.png',
    alt: 'Visual approval workflow designer screenshot',
    link: '/guide/workflow',
    linkText: 'Explore Workflows',
  },
  {
    key: 'integration',
    label: 'System Integration',
    title: 'External App Credentials, Open APIs & Reliable Delivery',
    desc: 'Issue isolated credentials and API allowlists to external systems, and track outbound delivery jobs with automatic retries.',
    src: '/screenshots/integration-apps.png',
    alt: 'System integration application management screenshot',
    link: '/guide/integration',
    linkText: 'Start System Integration',
  },
  {
    key: 'jobs',
    label: 'Scheduled Jobs',
    title: 'Cron Scheduling & Multi-Replica Protection',
    desc: 'Manage compiled C# jobs, HTTP callbacks, and SQL jobs from one dashboard with built-in cluster deduplication and execution logs.',
    src: '/screenshots/scheduled-jobs.png',
    alt: 'Scheduled jobs dashboard screenshot',
    link: '/guide/scheduled-jobs',
    linkText: 'Read Scheduled Jobs',
  },
]

const items = computed(() => (props.locale === 'en' ? enItems : zhItems))
const zoomHint = computed(() =>
  props.locale === 'en' ? 'Click to open full-size image' : '点击查看高清原图',
)
const activeKey = ref('vue')
const current = computed(
  () => items.value.find((item) => item.key === activeKey.value) ?? items.value[0],
)
</script>

<template>
  <div v-if="current" class="tenon-gallery">
    <div class="tenon-gallery-tabs" role="tablist">
      <button
        v-for="item in items"
        :key="item.key"
        type="button"
        role="tab"
        :aria-selected="item.key === current.key"
        class="tenon-gallery-tab"
        :class="{ 'is-active': item.key === current.key }"
        @click="activeKey = item.key"
      >
        {{ item.label }}
      </button>
    </div>

    <div class="tenon-gallery-frame">
      <div class="tenon-gallery-bar">
        <span class="tenon-dot tenon-dot-r" />
        <span class="tenon-dot tenon-dot-y" />
        <span class="tenon-dot tenon-dot-g" />
        <span class="tenon-gallery-bar-title">{{ current.title }}</span>
      </div>
      <a
        :href="current.src"
        target="_blank"
        rel="noopener"
        class="tenon-gallery-stage"
        :title="zoomHint"
      >
        <img :src="current.src" :alt="current.alt" loading="lazy" />
      </a>
      <div class="tenon-gallery-caption">
        <p class="tenon-gallery-desc">{{ current.desc }}</p>
        <a :href="current.link" class="tenon-gallery-link">
          {{ current.linkText }} →
        </a>
      </div>
    </div>
  </div>
</template>

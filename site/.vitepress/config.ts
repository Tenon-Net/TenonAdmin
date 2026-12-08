import { defineConfig } from 'vitepress'

// TenonAdmin 文档门面站配置。双语：英文（默认，根路径）+ 简体中文（/zh/）。
// 自定义域 tenon.52moyu.net → base '/'。加语种只需在 locales 里再加一块 + 对应目录。

// ── English (default locale, root path) ──
const enGuideSidebar = [
  {
    text: 'Get Started',
    items: [
      { text: 'Quick Start', link: '/guide/getting-started' },
      { text: 'Core Concepts', link: '/guide/concepts' },
      { text: 'Choosing a Frontend Template', link: '/guide/frontend-templates' },
    ],
  },
  {
    text: 'Build a Business Module',
    items: [
      { text: 'Build a Backend Module', link: '/guide/business-module' },
      { text: 'Build a Vue Page', link: '/guide/frontend-page' },
      { text: 'Build a React Page', link: '/guide/frontend-page-react' },
    ],
  },
  {
    text: 'Common Capabilities',
    items: [
      { text: 'Permission Insight & Role Matrix', link: '/guide/permission-insight' },
      { text: 'Excel Import & Export', link: '/guide/import-export' },
      { text: 'Object Storage (S3 / OSS / MinIO)', link: '/guide/object-storage' },
      { text: 'Scheduled Jobs', link: '/guide/scheduled-jobs' },
      { text: 'Approval Workflows', link: '/guide/workflow' },
      { text: 'System Integration: Quick Start', link: '/guide/integration' },
      { text: 'System Integration: Developer Reference', link: '/guide/integration-reference' },
    ],
  },
  {
    text: 'Customize & Multi-Database',
    items: [
      { text: 'Replace Built-in Services', link: '/guide/replace-service' },
      { text: 'Configure Multiple Databases', link: '/guide/multi-database' },
    ],
  },
  {
    text: 'Deployment',
    items: [
      { text: 'Production Config & Security Baseline', link: '/guide/deployment/' },
      { text: 'Traditional Deployment (Monolith / Proxy / CDN)', link: '/guide/deployment/traditional' },
      { text: 'Docker & Multi-Replica Scaling', link: '/guide/deployment/docker' },
    ],
  },
  {
    text: 'Upgrade & Help',
    items: [
      { text: 'Syncing Upstream Updates (Fork)', link: '/guide/sync-fork' },
      { text: 'FAQ', link: '/faq' },
      { text: 'Changelog', link: '/changelog' },
    ],
  },
]

const enVueSidebar = [
  {
    text: 'Getting Started',
    items: [
      { text: 'Single-Page Quick Start', link: '/frontend/getting-started' },
      { text: 'Project Structure & Startup', link: '/frontend/structure' },
    ],
  },
  {
    text: 'Routing & Portal',
    items: [
      { text: 'Routing & Dynamic Menus', link: '/frontend/routing' },
      { text: 'Multi-App Portal & Route Guards', link: '/frontend/portal-guards' },
    ],
  },
  {
    text: 'Requests, Permissions & i18n',
    items: [
      { text: 'HTTP Requests & Error Handling', link: '/frontend/request' },
      { text: 'API Contract & Error Codes', link: '/frontend/api-contract' },
      { text: 'Frontend Permissions', link: '/frontend/permission' },
      { text: 'Internationalization (i18n)', link: '/frontend/i18n' },
    ],
  },
  {
    text: 'Appearance & Components',
    items: [
      { text: 'Themes, Icons & Shared Components', link: '/frontend/appearance' },
      { text: 'Standalone Vue Packages', link: '/components/' },
      { text: 'ProTable — Column-Driven Table', link: '/components/pro-table' },
      { text: 'IconPicker — Icon Selector', link: '/components/icon-picker' },
    ],
  },
]

const enReactSidebar = [
  {
    text: 'Getting Started',
    items: [
      { text: 'Single-Page Quick Start', link: '/frontend-react/getting-started' },
      { text: 'Project Structure & Startup', link: '/frontend-react/structure' },
    ],
  },
  {
    text: 'Routing & Portal',
    items: [
      { text: 'Routing & Dynamic Menus', link: '/frontend-react/routing' },
      { text: 'Multi-App Portal & Route Guards', link: '/frontend-react/portal-guards' },
    ],
  },
  {
    text: 'Requests, Permissions & i18n',
    items: [
      { text: 'HTTP Requests & Error Handling', link: '/frontend-react/request' },
      { text: 'API Contract & Error Codes', link: '/frontend-react/api-contract' },
      { text: 'Frontend Permissions', link: '/frontend-react/permission' },
      { text: 'Internationalization (i18n)', link: '/frontend-react/i18n' },
    ],
  },
  {
    text: 'Appearance & Components',
    items: [
      { text: 'Themes, Icons & Shared Components', link: '/frontend-react/appearance' },
    ],
  },
]

const enStandardSidebar = [
  {
    text: 'Coding Standards',
    items: [
      { text: 'Backend Standards', link: '/standard/backend' },
      { text: 'Frontend Standards (Vue / React)', link: '/standard/frontend' },
      { text: 'Git Commit Conventions', link: '/standard/commit' },
    ],
  },
  {
    text: 'Community & AI Tools',
    items: [
      { text: 'AI-Assisted Dev (Agent Skills)', link: '/community/agent-skills' },
      { text: 'Contributing & Testing', link: '/community/contributing' },
    ],
  },
]

const enThemeConfig = {
  nav: [
    { text: 'Guide', link: '/guide/getting-started' },
    { text: 'Backend', link: '/backend/architecture' },
    {
      text: 'Frontend',
      items: [
        { text: 'Vue Template (web/)', link: '/frontend/getting-started' },
        { text: 'React Template (web-react/)', link: '/frontend-react/getting-started' },
        { text: 'Standalone Vue Packages', link: '/components/' },
      ],
    },
    { text: 'Standards & Community', link: '/standard/backend' },
    { text: 'Live Demo', link: 'https://tenonadmin.52moyu.net/login' },
    { text: '0.8.1', link: '/changelog' },
  ],
  sidebar: {
    '/guide/': enGuideSidebar,
    '/faq': enGuideSidebar,
    '/changelog': enGuideSidebar,
    '/backend/': [
      {
        text: 'Architecture & Requests',
        items: [
          { text: 'Architecture & Project Structure', link: '/backend/architecture' },
          { text: 'Request Pipeline', link: '/backend/request-pipeline' },
          { text: 'Replaceability Design', link: '/backend/replaceability' },
        ],
      },
      {
        text: 'Auth & Security',
        items: [
          { text: 'Authentication, Sessions & Tokens', link: '/backend/auth-security' },
          { text: 'Security Hardening & MFA', link: '/backend/security-hardening' },
          { text: 'External Login (SSO)', link: '/backend/external-login' },
        ],
      },
      {
        text: 'Data & Permissions',
        items: [
          { text: 'Data Layer, Entities & Auditing', link: '/backend/data-layer' },
          { text: 'Multi-Org Data Permissions', link: '/backend/data-scope' },
        ],
      },
      {
        text: 'Messaging & Ops',
        items: [
          { text: 'Realtime Notifications (SignalR)', link: '/backend/realtime' },
          { text: 'Event Bus', link: '/backend/event-bus' },
          { text: 'Health Checks & Ops Endpoints', link: '/backend/ops' },
        ],
      },
    ],
    '/frontend/': enVueSidebar,
    '/components/': enVueSidebar,
    '/frontend-react/': enReactSidebar,
    '/standard/': enStandardSidebar,
    '/community/': enStandardSidebar,
  },
  editLink: {
    pattern: 'https://github.com/Tenon-Net/TenonAdmin/edit/main/site/:path',
    text: 'Edit this page on GitHub',
  },
  footer: {
    message: 'Released under the Apache License 2.0',
    copyright: 'Copyright © 2025 TenonAdmin',
  },
}

// ── 简体中文 (/zh/) ──
const zhGuideSidebar = [
  {
    text: '入门',
    items: [
      { text: '快速开始', link: '/zh/guide/getting-started' },
      { text: '核心概念', link: '/zh/guide/concepts' },
      { text: '选择前端模板', link: '/zh/guide/frontend-templates' },
    ],
  },
  {
    text: '开发业务模块',
    items: [
      { text: '开发后端模块', link: '/zh/guide/business-module' },
      { text: '开发 Vue 页面', link: '/zh/guide/frontend-page' },
      { text: '开发 React 页面', link: '/zh/guide/frontend-page-react' },
    ],
  },
  {
    text: '常用业务能力',
    items: [
      { text: '权限视图与角色对比矩阵', link: '/zh/guide/permission-insight' },
      { text: 'Excel 导入与导出', link: '/zh/guide/import-export' },
      { text: '对象存储（S3 / OSS / MinIO）', link: '/zh/guide/object-storage' },
      { text: '定时任务', link: '/zh/guide/scheduled-jobs' },
      { text: '审批工作流', link: '/zh/guide/workflow' },
      { text: '系统集成：快速上手', link: '/zh/guide/integration' },
      { text: '系统集成：开发参考', link: '/zh/guide/integration-reference' },
    ],
  },
  {
    text: '定制与多库',
    items: [
      { text: '替换内置服务', link: '/zh/guide/replace-service' },
      { text: '配置多数据库连接', link: '/zh/guide/multi-database' },
    ],
  },
  {
    text: '部署上线',
    items: [
      { text: '生产配置与安全基线', link: '/zh/guide/deployment/' },
      { text: '传统部署（单体 / 反代 / CDN）', link: '/zh/guide/deployment/traditional' },
      { text: 'Docker 部署与多副本扩容', link: '/zh/guide/deployment/docker' },
    ],
  },
  {
    text: '升级与帮助',
    items: [
      { text: '同步上游更新（Fork）', link: '/zh/guide/sync-fork' },
      { text: '常见问题', link: '/zh/faq' },
      { text: '更新日志', link: '/zh/changelog' },
    ],
  },
]

const zhVueSidebar = [
  {
    text: '入门与结构',
    items: [
      { text: '单页快速上手', link: '/zh/frontend/getting-started' },
      { text: '目录结构与启动流程', link: '/zh/frontend/structure' },
    ],
  },
  {
    text: '路由与门户',
    items: [
      { text: '路由与动态菜单', link: '/zh/frontend/routing' },
      { text: '多应用门户与路由守卫', link: '/zh/frontend/portal-guards' },
    ],
  },
  {
    text: '请求、权限与国际化',
    items: [
      { text: 'HTTP 请求与错误处理', link: '/zh/frontend/request' },
      { text: '后端接口契约与错误码', link: '/zh/frontend/api-contract' },
      { text: '权限控制', link: '/zh/frontend/permission' },
      { text: '国际化（i18n）', link: '/zh/frontend/i18n' },
    ],
  },
  {
    text: '外观与组件',
    items: [
      { text: '主题、图标与常用组件', link: '/zh/frontend/appearance' },
      { text: '独立组件包概览', link: '/zh/components/' },
      { text: 'ProTable 列驱动表格', link: '/zh/components/pro-table' },
      { text: 'IconPicker 图标选择器', link: '/zh/components/icon-picker' },
    ],
  },
]

const zhReactSidebar = [
  {
    text: '入门与结构',
    items: [
      { text: '单页快速上手', link: '/zh/frontend-react/getting-started' },
      { text: '目录结构与启动流程', link: '/zh/frontend-react/structure' },
    ],
  },
  {
    text: '路由与门户',
    items: [
      { text: '路由与动态菜单', link: '/zh/frontend-react/routing' },
      { text: '多应用门户与路由守卫', link: '/zh/frontend-react/portal-guards' },
    ],
  },
  {
    text: '请求、权限与国际化',
    items: [
      { text: 'HTTP 请求与错误处理', link: '/zh/frontend-react/request' },
      { text: '后端接口契约与错误码', link: '/zh/frontend-react/api-contract' },
      { text: '权限控制', link: '/zh/frontend-react/permission' },
      { text: '国际化（i18n）', link: '/zh/frontend-react/i18n' },
    ],
  },
  {
    text: '外观与组件',
    items: [
      { text: '主题、图标与常用组件', link: '/zh/frontend-react/appearance' },
    ],
  },
]

const zhStandardSidebar = [
  {
    text: '开发规范',
    items: [
      { text: '后端开发规范', link: '/zh/standard/backend' },
      { text: '前端开发规范（Vue / React）', link: '/zh/standard/frontend' },
      { text: 'Git 提交规范', link: '/zh/standard/commit' },
    ],
  },
  {
    text: '社区与工具',
    items: [
      { text: 'AI 辅助开发（Agent Skills）', link: '/zh/community/agent-skills' },
      { text: '参与贡献与测试说明', link: '/zh/community/contributing' },
    ],
  },
]

const zhThemeConfig = {
  nav: [
    { text: '指南', link: '/zh/guide/getting-started' },
    { text: '后端', link: '/zh/backend/architecture' },
    {
      text: '前端',
      items: [
        { text: 'Vue 模板（web/）', link: '/zh/frontend/getting-started' },
        { text: 'React 模板（web-react/）', link: '/zh/frontend-react/getting-started' },
        { text: 'Vue 独立组件包', link: '/zh/components/' },
      ],
    },
    { text: '规范与参与', link: '/zh/standard/backend' },
    { text: '在线预览', link: 'https://tenonadmin.52moyu.net/login' },
    { text: '0.8.1', link: '/zh/changelog' },
  ],
  sidebar: {
    '/zh/guide/': zhGuideSidebar,
    '/zh/faq': zhGuideSidebar,
    '/zh/changelog': zhGuideSidebar,
    '/zh/backend/': [
      {
        text: '架构与请求',
        items: [
          { text: '架构分层与项目结构', link: '/zh/backend/architecture' },
          { text: '请求处理流程', link: '/zh/backend/request-pipeline' },
          { text: '可替换性设计原理', link: '/zh/backend/replaceability' },
        ],
      },
      {
        text: '认证与安全',
        items: [
          { text: '认证、会话与令牌', link: '/zh/backend/auth-security' },
          { text: '安全防护与多因素认证', link: '/zh/backend/security-hardening' },
          { text: '外部登录（SSO）', link: '/zh/backend/external-login' },
        ],
      },
      {
        text: '数据与权限',
        items: [
          { text: '数据层、实体与审计', link: '/zh/backend/data-layer' },
          { text: '多组织数据权限', link: '/zh/backend/data-scope' },
        ],
      },
      {
        text: '通信与运维',
        items: [
          { text: '实时通知（SignalR）', link: '/zh/backend/realtime' },
          { text: '事件总线', link: '/zh/backend/event-bus' },
          { text: '健康检查与运维监控', link: '/zh/backend/ops' },
        ],
      },
    ],
    '/zh/frontend/': zhVueSidebar,
    '/zh/components/': zhVueSidebar,
    '/zh/frontend-react/': zhReactSidebar,
    '/zh/standard/': zhStandardSidebar,
    '/zh/community/': zhStandardSidebar,
  },
  editLink: {
    pattern: 'https://github.com/Tenon-Net/TenonAdmin/edit/main/site/:path',
    text: '在 GitHub 上编辑本页',
  },
  footer: {
    message: '基于 Apache License 2.0 开源',
    copyright: 'Copyright © 2025 TenonAdmin',
  },
  docFooter: {
    prev: '上一页',
    next: '下一页',
  },
  outline: { label: '本页目录' },
  lastUpdatedText: '最后更新',
  returnToTopLabel: '返回顶部',
  darkModeSwitchLabel: '外观',
  sidebarMenuLabel: '菜单',
}

export default defineConfig({
  base: '/',
  title: 'TenonAdmin',
  lastUpdated: true,
  cleanUrls: true,
  head: [
    ['link', { rel: 'icon', href: '/favicon.ico', sizes: 'any' }],
    ['link', { rel: 'icon', type: 'image/png', sizes: '32x32', href: '/favicon-32.png' }],
    ['link', { rel: 'icon', type: 'image/png', sizes: '16x16', href: '/favicon-16.png' }],
    ['link', { rel: 'apple-touch-icon', sizes: '180x180', href: '/apple-touch-icon.png' }],
    ['meta', { name: 'theme-color', content: '#0052D4' }],
  ],
  themeConfig: {
    logo: '/tenon-mark.png',
    socialLinks: [
      { icon: 'github', link: 'https://github.com/Tenon-Net/TenonAdmin' },
    ],
    search: {
      provider: 'local',
    },
  },
  locales: {
    root: {
      label: 'English',
      lang: 'en',
      description: 'Add a .NET 10 admin framework in three lines. Install via NuGet and start with zero config. Customize and upgrade without forking, with Vue or React frontends.',
      themeConfig: enThemeConfig,
    },
    zh: {
      label: '简体中文',
      lang: 'zh-CN',
      link: '/zh/',
      description: '三行代码，为 .NET 10 接入后台管理框架。通过 NuGet 安装，零配置启动。不改框架源码就能定制和升级，前端可选 Vue 或 React。',
      themeConfig: zhThemeConfig,
    },
  },
})

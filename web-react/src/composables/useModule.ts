/**
 * 应用模块初始化与切换工具集：
 * 负责登录后并发拉取模块列表/权限码/用户档案、写入 auth store，并在切换应用时清理旧页签。
 */
import { useAuthStore, homePath } from '@/stores/auth'
import { useUserStore } from '@/stores/user'
import { useTabsStore } from '@/stores/tabs'
import { personalApi } from '@/api'
import type { ApiId } from '@/types/api'

export type EnterResult = { chooser: true } | { chooser: false; moduleId: ApiId }

// 模块级函数供守卫和页面复用；React 路由从 menuTree 反应式派生。

export async function enter(moduleId: ApiId): Promise<EnterResult> {
  const tree = await personalApi.menu(moduleId)
  useAuthStore.setState({ menuTree: tree, currentModuleId: moduleId, routesReady: true })
  return { chooser: false, moduleId }
}

// 返回首页，由持有 router 上下文的调用方导航。
export async function switchModule(moduleId: ApiId): Promise<string> {
  await enter(moduleId)
  // 旧应用的标签在新应用中可能成为死链。
  useTabsStore.getState().clearTabs()
  return homePath(useAuthStore.getState())
}

export async function setDefault(moduleId: ApiId): Promise<void> {
  await personalApi.setDefaultModule(moduleId)
  useAuthStore.setState({ defaultModuleId: moduleId })
}

// 合并 StrictMode 重挂载和并发调用；settle 后清空，不缓存结果。
let inflight: Promise<EnterResult> | null = null

// profile 失败沿用登录快照；无快照时按普通用户处理。
export function enterInitial(): Promise<EnterResult> {
  inflight ??= doEnterInitial().finally(() => {
    inflight = null
  })
  return inflight
}

async function doEnterInitial(): Promise<EnterResult> {
  const [{ modules, defaultModuleId }, perm, profile] = await Promise.all([
    personalApi.modules(),
    personalApi
      .permissions()
      .then((codes) => ({ ok: true, codes }))
      .catch(() => ({ ok: false, codes: [] as string[] })),
    personalApi
      .profile()
      .then((p) => ({ sadm: p.isSuperAdmin, avatar: p.avatar ?? null }))
      .catch(() => ({ sadm: useUserStore.getState().userInfo?.isSuperAdmin ?? false, avatar: null })),
  ])

  useAuthStore.setState({
    modules,
    defaultModuleId: defaultModuleId ?? null,
    permissionCodes: perm.codes,
    permissionsLoaded: perm.ok,
    isSuperAdmin: profile.sadm,
  })
  useUserStore.setState((s) => (s.userInfo ? { userInfo: { ...s.userInfo, avatar: profile.avatar } } : {}))

  if (modules.length === 0) return { chooser: true }
  // 只恢复当前仍有权访问的上次应用。
  const remembered = useAuthStore.getState().currentModuleId
  if (remembered && modules.some((m) => m.id === remembered)) return enter(remembered)
  if (modules.length === 1) return enter(modules[0]!.id)
  if (defaultModuleId && modules.some((m) => m.id === defaultModuleId)) return enter(defaultModuleId)
  return { chooser: true }
}

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { App, AutoComplete, Badge, Button, Empty, Input, Segmented, Spin, Tag } from 'antd'
import { useLocation, useSearchParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import { rbacInsightApi } from '@/api'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import { useHasPerm } from '@/stores/auth'
import { translateError } from '@/utils/error'
import {
  DataScopeType,
  type InsightUserItem,
  type MenuPermissionTrace,
  type PermissionInsightOverview,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import {
  buildEnabledActionMenuSet,
  buildQuickSearchOptions,
  countEffectiveRoleMenus,
  countHealthIssues,
  formatFocusQuery,
  idKey,
  parseFocusQuery,
  parseHealthFindingQuery,
  type InsightFocus,
  type InsightFocusKind,
} from './insightModel'
import { TargetSidebar } from './components/TargetSidebar'
import { RelationTree } from './components/RelationTree'
import { PermissionDetailList } from './components/PermissionDetailList'
import { HealthCheckDrawer } from './components/HealthCheckDrawer'
import './permission-insight.css'

const PAGE_SIZE = 60

const EMPTY_OVERVIEW: PermissionInsightOverview = {
  modules: [],
  menus: [],
  orgs: [],
  roles: [],
  health: {
    unusedRoleIds: [],
    orphanMenuIds: [],
    buttonsWithoutPermissionIds: [],
    usersWithoutRoleCount: 0,
    overlapUsersCount: 0,
    highSensitivityMenuIds: [],
    superAdminCount: 0,
  },
}

export default function PermissionInsightPage() {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const has = useHasPerm()
  const pageActive = useCachedPageActive()
  const location = useLocation()
  const [searchParams, setSearchParams] = useSearchParams()

  const canOverview = has('GET:/api/v1/sys/rbac/insight/overview')
  const canUsers = has('GET:/api/v1/sys/rbac/insight/users')
  const canInspectUser = has('GET:/api/v1/sys/rbac/insight/user/{id}')
  const canInspectRole = has('GET:/api/v1/sys/rbac/insight/role/{id}')
  const canInspectMenu = has('GET:/api/v1/sys/rbac/insight/menu/{id}')

  const canUserMode = canUsers && canInspectUser
  const canRoleMode = canOverview && canInspectRole
  const canMenuMode = canOverview && canInspectMenu
  const hasAnyMode = canUserMode || canRoleMode || canMenuMode

  const canInspectKind = useCallback(
    (kind: InsightFocusKind): boolean => {
      if (kind === 'user') return canInspectUser
      if (kind === 'role') return canInspectRole
      return canInspectMenu
    },
    [canInspectUser, canInspectRole, canInspectMenu],
  )

  const [overviewLoading, setOverviewLoading] = useState(false)
  const [overview, setOverview] = useState<PermissionInsightOverview>(EMPTY_OVERVIEW)

  const [usersLoading, setUsersLoading] = useState(false)
  const [loadingMoreUsers, setLoadingMoreUsers] = useState(false)
  const [users, setUsers] = useState<InsightUserItem[]>([])
  const [usersTotal, setUsersTotal] = useState(0)
  const [userPage, setUserPage] = useState(1)
  const [userFilter, setUserFilter] = useState<'all' | 'noRole' | 'overlap'>('all')
  const [userKeyword, setUserKeyword] = useState('')

  const [mode, setMode] = useState<InsightFocusKind>(() =>
    canUserMode ? 'user' : canRoleMode ? 'role' : 'menu',
  )
  const [rightView, setRightView] = useState<'graph' | 'detail' | 'dataScope'>('graph')
  const [detailModuleFilter, setDetailModuleFilter] = useState<string>('__all__')
  const [quickQuery, setQuickQuery] = useState('')
  const [quickRemoteUsers, setQuickRemoteUsers] = useState<InsightUserItem[]>([])
  const [healthDrawerOpen, setHealthDrawerOpen] = useState(false)

  const [focus, setFocus] = useState<InsightFocus | null>(null)
  const [history, setHistory] = useState<InsightFocus[]>([])
  const [traceLoading, setTraceLoading] = useState(false)
  const [userTrace, setUserTrace] = useState<UserPermissionTrace | null>(null)
  const [roleTrace, setRoleTrace] = useState<RolePermissionTrace | null>(null)
  const [menuTrace, setMenuTrace] = useState<MenuPermissionTrace | null>(null)

  const traceSeqRef = useRef(0)
  const focusRef = useRef<InsightFocus | null>(null)
  focusRef.current = focus
  const pathnameRef = useRef(location.pathname)
  pathnameRef.current = location.pathname
  const searchParamsRef = useRef(searchParams)
  searchParamsRef.current = searchParams

  const loadTrace = useCallback(
    async (target: InsightFocus) => {
      if (!canInspectKind(target.kind)) return
      const reqId = ++traceSeqRef.current
      setTraceLoading(true)
      setUserTrace(null)
      setRoleTrace(null)
      setMenuTrace(null)
      try {
        if (target.kind === 'user') {
          const data = await rbacInsightApi.user(target.id)
          if (reqId === traceSeqRef.current) setUserTrace(data)
        } else if (target.kind === 'role') {
          const data = await rbacInsightApi.role(target.id)
          if (reqId === traceSeqRef.current) setRoleTrace(data)
        } else {
          const data = await rbacInsightApi.menu(target.id)
          if (reqId === traceSeqRef.current) setMenuTrace(data)
        }
      } catch (e) {
        message.error(translateError(e))
      } finally {
        if (reqId === traceSeqRef.current) setTraceLoading(false)
      }
    },
    [canInspectKind, message],
  )

  const clearOneShotSearchParams = useCallback(() => {
    if (pathnameRef.current !== '/system/permission-insight') return
    setSearchParams(
      (prev) => {
        if (!prev.has('finding') && !prev.has('q')) return prev
        const copy = new URLSearchParams(prev)
        copy.delete('finding')
        copy.delete('q')
        return copy
      },
      { replace: true },
    )
  }, [setSearchParams])

  const applyFocus = useCallback(
    (next: InsightFocus, pushHistory = true) => {
      if (!canInspectKind(next.kind)) return
      const current = focusRef.current
      if (pushHistory && current && (current.kind !== next.kind || idKey(current.id) !== idKey(next.id))) {
        setHistory((prev) => [...prev.slice(-9), current])
      }
      setFocus(next)
      setMode(next.kind)
      if (next.kind === 'menu') setRightView('graph')
      if (pathnameRef.current === '/system/permission-insight') {
        setSearchParams(
          (prev) => {
            const copy = new URLSearchParams(prev)
            copy.delete('finding')
            copy.delete('q')
            copy.set('focus', formatFocusQuery(next))
            return copy
          },
          { replace: true },
        )
      }
      void loadTrace(next)
    },
    [canInspectKind, loadTrace, setSearchParams],
  )

  const loadUsers = useCallback(
    async (kw: string, filter: 'all' | 'noRole' | 'overlap', page = 1, append = false) => {
      if (!canUsers) return []
      if (append) setLoadingMoreUsers(true)
      else setUsersLoading(true)
      try {
        const res = await rbacInsightApi.users({
          page,
          pageSize: PAGE_SIZE,
          keyword: kw.trim() || undefined,
          filter,
        })
        setUserPage(page)
        setUsersTotal(res.total)
        setUsers((prev) => (append ? [...prev, ...res.items] : res.items))
        return res.items
      } catch (e) {
        message.error(translateError(e))
        return []
      } finally {
        setUsersLoading(false)
        setLoadingMoreUsers(false)
      }
    },
    [canUsers, message],
  )

  const initializedRef = useRef(false)
  useEffect(() => {
    if (initializedRef.current) return
    let active = true
    ;(async () => {
      if (canOverview) setOverviewLoading(true)
      try {
        const [ov, userList] = await Promise.all([
          canOverview ? rbacInsightApi.overview() : Promise.resolve(EMPTY_OVERVIEW),
          canUsers ? loadUsers('', 'all', 1, false) : Promise.resolve([] as InsightUserItem[]),
        ])
        if (!active) return
        // 仅在当次挂载真实完成首轮拉取后标记，避免 React StrictMode 二次挂载提前短路并永久锁死 loading。
        initializedRef.current = true
        setOverview(ov)

        const currentParams = searchParamsRef.current
        const rawFocus = currentParams.get('focus')
        const rawFinding = currentParams.get('finding')
        const rawQ = (currentParams.get('q') ?? '').trim()

        if (parseHealthFindingQuery(rawFinding) && canOverview) {
          setHealthDrawerOpen(true)
          clearOneShotSearchParams()
        }

        const parsed = parseFocusQuery(rawFocus)
        if (parsed && canInspectKind(parsed.kind)) {
          applyFocus(parsed, false)
          return
        }

        if (rawQ) {
          setQuickQuery(rawQ)
          const topHit = buildQuickSearchOptions({
            keyword: rawQ,
            users: userList,
            roles: ov.roles,
            menus: ov.menus,
            canUser: canInspectUser,
            canRole: canInspectRole,
            canMenu: canInspectMenu,
          })[0]
          const hitFocus = topHit ? parseFocusQuery(topHit.value) : null
          if (hitFocus) {
            applyFocus(hitFocus, false)
            setQuickQuery('')
            return
          }
          clearOneShotSearchParams()
        }

        if (canUserMode && userList[0]) {
          applyFocus({ kind: 'user', id: userList[0].id }, false)
        } else if (canRoleMode && ov.roles[0]) {
          applyFocus({ kind: 'role', id: ov.roles[0].id }, false)
        } else if (canMenuMode) {
          const firstMenu = ov.menus.find((m) => m.type === 2 || m.type === 3)
          if (firstMenu) applyFocus({ kind: 'menu', id: firstMenu.id }, false)
        }
      } catch (e) {
        if (active) message.error(translateError(e))
      } finally {
        if (active) setOverviewLoading(false)
      }
    })()
    return () => {
      active = false
    }
  }, [
    applyFocus,
    canInspectKind,
    canInspectMenu,
    canInspectRole,
    canInspectUser,
    canMenuMode,
    canOverview,
    canRoleMode,
    canUserMode,
    canUsers,
    clearOneShotSearchParams,
    loadUsers,
    message,
  ])

  const mergedQuickUsers = useMemo(() => {
    const seen = new Set<string>()
    const out: InsightUserItem[] = []
    for (const u of [...quickRemoteUsers, ...users]) {
      const k = idKey(u.id)
      if (!seen.has(k)) {
        seen.add(k)
        out.push(u)
      }
    }
    return out
  }, [quickRemoteUsers, users])

  useEffect(() => {
    const kw = quickQuery.trim()
    if (!kw || !canUserMode) {
      setQuickRemoteUsers([])
      return
    }
    const timer = setTimeout(async () => {
      try {
        const res = await rbacInsightApi.users({ page: 1, pageSize: 10, keyword: kw })
        setQuickRemoteUsers(res.items)
      } catch {
        // 快查远端候选失败时静默降级为本地已加载列表。
      }
    }, 180)
    return () => clearTimeout(timer)
  }, [quickQuery, canUserMode])

  const rawFocusParam = searchParams.get('focus')
  const rawFindingParam = searchParams.get('finding')
  const rawQParam = searchParams.get('q')

  useEffect(() => {
    if (!initializedRef.current || !pageActive || location.pathname !== '/system/permission-insight') return
    const parsed = parseFocusQuery(rawFocusParam)
    if (
      parsed &&
      canInspectKind(parsed.kind) &&
      (!focusRef.current || focusRef.current.kind !== parsed.kind || idKey(focusRef.current.id) !== idKey(parsed.id))
    ) {
      applyFocus(parsed, false)
    }
    if (parseHealthFindingQuery(rawFindingParam) && canOverview) {
      setHealthDrawerOpen(true)
      clearOneShotSearchParams()
    }
    if (rawQParam?.trim()) {
      const kw = rawQParam.trim()
      setQuickQuery(kw)
      const topHit = buildQuickSearchOptions({
        keyword: kw,
        users: mergedQuickUsers,
        roles: overview.roles,
        menus: overview.menus,
        canUser: canInspectUser,
        canRole: canInspectRole,
        canMenu: canInspectMenu,
      })[0]
      const hitFocus = !parsed && topHit ? parseFocusQuery(topHit.value) : null
      if (hitFocus) {
        applyFocus(hitFocus)
        setQuickQuery('')
      } else {
        clearOneShotSearchParams()
      }
    }
  }, [
    pageActive,
    location.pathname,
    rawFocusParam,
    rawFindingParam,
    rawQParam,
    applyFocus,
    canInspectKind,
    canOverview,
    clearOneShotSearchParams,
    mergedQuickUsers,
    overview.roles,
    overview.menus,
    canInspectUser,
    canInspectRole,
    canInspectMenu,
  ])

  const firstFilterRender = useRef(true)
  useEffect(() => {
    if (firstFilterRender.current) {
      firstFilterRender.current = false
      return
    }
    if (!canUsers) return
    const timer = setTimeout(() => {
      void loadUsers(userKeyword, userFilter, 1, false)
    }, 180)
    return () => clearTimeout(timer)
  }, [userKeyword, userFilter, canUsers, loadUsers])

  const goBack = useCallback(() => {
    setHistory((prev) => {
      const target = prev[prev.length - 1]
      if (!target) return prev
      applyFocus(target, false)
      return prev.slice(0, -1)
    })
  }, [applyFocus])

  useEffect(() => {
    if (!pageActive || location.pathname !== '/system/permission-insight') return
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || e.defaultPrevented) return
      if (healthDrawerOpen || history.length === 0) return
      const activeTag = (document.activeElement as HTMLElement | null)?.tagName
      if (activeTag === 'INPUT' || activeTag === 'TEXTAREA') return
      if (document.querySelector('.ant-modal-wrap:not([style*="display: none"])')) return
      goBack()
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [pageActive, location.pathname, goBack, healthDrawerOpen, history.length])

  const switchMode = (nextMode: InsightFocusKind) => {
    setMode(nextMode)
    if (focus?.kind === nextMode) return
    if (nextMode === 'user' && canInspectUser && users[0]) {
      applyFocus({ kind: 'user', id: users[0].id })
    } else if (nextMode === 'role' && canInspectRole && overview.roles[0]) {
      applyFocus({ kind: 'role', id: overview.roles[0].id })
    } else if (nextMode === 'menu' && canInspectMenu) {
      const firstMenu = overview.menus.find((m) => m.type === 2 || m.type === 3)
      if (firstMenu) applyFocus({ kind: 'menu', id: firstMenu.id })
    }
  }

  const modeOptions = useMemo(() => {
    const out: { label: string; value: InsightFocusKind }[] = []
    if (canUserMode) out.push({ label: t('permissionInsight.modes.user'), value: 'user' })
    if (canRoleMode) out.push({ label: t('permissionInsight.modes.role'), value: 'role' })
    if (canMenuMode) out.push({ label: t('permissionInsight.modes.menu'), value: 'menu' })
    return out
  }, [canUserMode, canRoleMode, canMenuMode, t])

  const quickOptions = useMemo(
    () =>
      buildQuickSearchOptions({
        keyword: quickQuery,
        users: mergedQuickUsers,
        roles: overview.roles,
        menus: overview.menus,
        canUser: canInspectUser,
        canRole: canInspectRole,
        canMenu: canInspectMenu,
      }),
    [quickQuery, mergedQuickUsers, overview.roles, overview.menus, canInspectUser, canInspectRole, canInspectMenu],
  )

  const healthIssueCount = useMemo(() => countHealthIssues(overview.health), [overview.health])
  const enabledActionMenuIds = useMemo(() => buildEnabledActionMenuSet(overview.menus), [overview.menus])

  const scopeLabel = (scopeType?: DataScopeType | null): string => {
    if (scopeType === DataScopeType.All) return t('role.scope.all')
    if (scopeType === DataScopeType.Org) return t('role.scope.org')
    if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
    if (scopeType === DataScopeType.Self) return t('role.scope.self')
    if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
    return t('role.scope.unconfigured')
  }

  if (!hasAnyMode) {
    return (
      <div className="pi-page">
        <div style={{ padding: '80px 0' }}>
          <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.noPermHint')} />
        </div>
      </div>
    )
  }

  return (
    <div className="pi-page">
      <header className="pi-toolbar">
        {modeOptions.length > 0 && (
          <Segmented
            size="small"
            value={mode}
            options={modeOptions}
            onChange={(v) => switchMode(v as InsightFocusKind)}
          />
        )}

        <div className="pi-toolbar-search">
          <AutoComplete
            value={quickQuery}
            options={quickOptions}
            style={{ width: '100%' }}
            onChange={setQuickQuery}
            onSelect={(val: string) => {
              const parsed = parseFocusQuery(val)
              if (parsed) {
                applyFocus(parsed)
                setQuickQuery('')
              }
            }}
          >
            <Input
              size="small"
              allowClear
              prefix={<AppIcon icon="ph:magnifying-glass" size={14} />}
              placeholder={t('permissionInsight.searchPlaceholder')}
            />
          </AutoComplete>
        </div>

        <div className="pi-toolbar-actions">
          {history.length > 0 && (
            <Button
              size="small"
              icon={<AppIcon icon="ph:arrows-left-right-duotone" size={14} />}
              onClick={goBack}
            >
              {t('permissionInsight.back')}
            </Button>
          )}
          {canOverview && (
            <Badge count={healthIssueCount} overflowCount={99} size="small">
              <Button
                size="small"
                loading={overviewLoading}
                icon={<AppIcon icon="ph:warning-octagon-duotone" size={14} />}
                onClick={() => setHealthDrawerOpen(true)}
              >
                {t('permissionInsight.healthCheck')}
              </Button>
            </Badge>
          )}
        </div>
      </header>

      <div className="pi-main-split">
        <TargetSidebar
          mode={mode}
          focus={focus}
          users={users}
          usersTotal={usersTotal}
          usersLoading={usersLoading}
          loadingMoreUsers={loadingMoreUsers}
          userFilter={userFilter}
          userKeyword={userKeyword}
          roles={overview.roles}
          modules={overview.modules}
          menus={overview.menus}
          onUserFilterChange={setUserFilter}
          onUserKeywordChange={setUserKeyword}
          onLoadMoreUsers={() => {
            if (!loadingMoreUsers && users.length < usersTotal) {
              void loadUsers(userKeyword, userFilter, userPage + 1, true)
            }
          }}
          onSelectUser={(id) => applyFocus({ kind: 'user', id })}
          onSelectRole={(id) => applyFocus({ kind: 'role', id })}
          onSelectMenu={(id) => applyFocus({ kind: 'menu', id })}
        />

        <section className="pi-detail-pane">
          {focus && (
            <div className="pi-pane-head">
              <div className="pi-pane-identity">
                {focus.kind === 'user' && userTrace && (
                  <>
                    <span className="pi-pane-title">{userTrace.user.name}</span>
                    <span className="pi-pane-sub">{userTrace.user.account}</span>
                    {userTrace.user.orgName && (
                      <span className="pi-pane-sub">· {userTrace.user.orgName}</span>
                    )}
                    {userTrace.user.isSuperAdmin && (
                      <Tag variant="filled" color="warning" style={{ marginInlineEnd: 0 }}>
                        {t('user.superAdmin')}
                      </Tag>
                    )}
                    {!userTrace.user.enabled && (
                      <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                        {t('permissionInsight.graph.disabled')}
                      </Tag>
                    )}
                    <Tag variant="filled" style={{ marginInlineEnd: 0 }}>
                      {t('permissionInsight.sidebar.permsCount', { count: userTrace.effectiveMenuIds.length })}
                    </Tag>
                  </>
                )}

                {focus.kind === 'role' && roleTrace && (
                  <>
                    <span className="pi-pane-title">{roleTrace.role.name}</span>
                    <span className="pi-pane-sub">{roleTrace.role.code}</span>
                    <Tag variant="filled" color="processing" style={{ marginInlineEnd: 0 }}>
                      {scopeLabel(roleTrace.role.scopeType)}
                    </Tag>
                    {!roleTrace.role.enabled && (
                      <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                        {t('permissionInsight.graph.disabled')}
                      </Tag>
                    )}
                    <Tag variant="filled" style={{ marginInlineEnd: 0 }}>
                      {t('permissionInsight.sidebar.holdersCount', { count: roleTrace.totalHolderCount })}
                    </Tag>
                    <Tag variant="filled" style={{ marginInlineEnd: 0 }}>
                      {t('permissionInsight.sidebar.permsCount', {
                        count: countEffectiveRoleMenus(roleTrace.role.menuIds, enabledActionMenuIds),
                      })}
                    </Tag>
                  </>
                )}

                {focus.kind === 'menu' && menuTrace && (
                  <>
                    <span className="pi-pane-title">{menuTrace.menu.title}</span>
                    {menuTrace.breadcrumb.length > 0 && (
                      <span className="pi-pane-sub">{menuTrace.breadcrumb.join(' / ')}</span>
                    )}
                    {!menuTrace.menu.enabled && (
                      <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                        {t('permissionInsight.graph.disabled')}
                      </Tag>
                    )}
                    {menuTrace.menu.isHighSensitivity && (
                      <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                        {t('permissionInsight.graph.highSens')}
                      </Tag>
                    )}
                  </>
                )}
              </div>

              {canOverview && (focus.kind === 'user' || focus.kind === 'role') && (
                <Segmented
                  size="small"
                  value={rightView}
                  options={[
                    { label: t('permissionInsight.tabs.graph'), value: 'graph' },
                    { label: t('permissionInsight.tabs.detail'), value: 'detail' },
                    { label: t('permissionInsight.tabs.dataScope'), value: 'dataScope' },
                  ]}
                  onChange={(v) => setRightView(v as 'graph' | 'detail' | 'dataScope')}
                />
              )}
            </div>
          )}

          <div className="pi-pane-body">
            <Spin spinning={traceLoading}>
              {rightView === 'graph' || focus?.kind === 'menu' || !canOverview ? (
                <RelationTree
                  focus={focus}
                  canInspectUser={canInspectUser}
                  canInspectRole={canInspectRole}
                  canInspectMenu={canInspectMenu}
                  overviewModules={overview.modules}
                  overviewMenus={overview.menus}
                  userTrace={userTrace}
                  roleTrace={roleTrace}
                  menuTrace={menuTrace}
                  onSelectUser={(id) => applyFocus({ kind: 'user', id })}
                  onSelectRole={(id) => applyFocus({ kind: 'role', id })}
                  onSelectMenu={(id) => applyFocus({ kind: 'menu', id })}
                  onOpenDetailModule={(modKey) => {
                    setDetailModuleFilter(modKey)
                    setRightView('detail')
                  }}
                />
              ) : (
                <PermissionDetailList
                  tab={rightView}
                  focus={focus}
                  initialModuleFilter={detailModuleFilter}
                  canInspectMenu={canInspectMenu}
                  overviewModules={overview.modules}
                  overviewMenus={overview.menus}
                  overviewOrgs={overview.orgs}
                  overviewRoles={overview.roles}
                  userTrace={userTrace}
                  roleTrace={roleTrace}
                  onSelectMenu={(id) => applyFocus({ kind: 'menu', id })}
                />
              )}
            </Spin>
          </div>
        </section>
      </div>

      {canOverview && (
        <HealthCheckDrawer
          open={healthDrawerOpen}
          health={overview.health}
          roles={overview.roles}
          menus={overview.menus}
          canUserMode={canUserMode}
          canInspectRole={canInspectRole}
          canInspectMenu={canInspectMenu}
          onClose={() => setHealthDrawerOpen(false)}
          onLocate={(kind, id) => applyFocus({ kind, id })}
          onFilterUsers={(f) => {
            if (!canUserMode) return
            setMode('user')
            setUserKeyword('')
            setUserFilter(f)
          }}
        />
      )}
    </div>
  )
}

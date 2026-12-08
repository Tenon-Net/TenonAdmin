import { useEffect, useMemo, useState } from 'react'
import { Button, Empty, Tag, Tooltip } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type MenuPermissionTrace,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import {
  buildEnabledActionMenuSet,
  buildRoleMenuGroups,
  computeHolderTruncation,
  countEffectiveRoleMenus,
  idKey,
  type InsightFocus,
} from '../insightModel'

interface RelationTreeProps {
  focus: InsightFocus | null
  canInspectUser: boolean
  canInspectRole: boolean
  canInspectMenu: boolean
  overviewModules: InsightModuleNode[]
  overviewMenus: InsightMenuNode[]
  userTrace: UserPermissionTrace | null
  roleTrace: RolePermissionTrace | null
  menuTrace: MenuPermissionTrace | null
  onSelectUser: (id: ApiId) => void
  onSelectRole: (id: ApiId) => void
  onSelectMenu: (id: ApiId) => void
  onOpenDetailModule: (moduleKey: string) => void
}

export function RelationTree({
  focus,
  canInspectUser,
  canInspectRole,
  canInspectMenu,
  overviewModules,
  overviewMenus,
  userTrace,
  roleTrace,
  menuTrace,
  onSelectUser,
  onSelectRole,
  onSelectMenu,
  onOpenDetailModule,
}: RelationTreeProps) {
  const { t, i18n } = useTranslation()
  const formatExpiry = (iso: string | null | undefined): string => {
    if (!iso) return ''
    const ms = Date.parse(iso)
    if (Number.isNaN(ms)) return iso
    return new Date(ms).toLocaleString(i18n.language || undefined, {
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hour12: false,
    })
  }
  const [expandedKeys, setExpandedKeys] = useState<Set<string>>(() => new Set())

  const roleModuleBranches = useMemo(() => {
    if (!roleTrace) return []
    return buildRoleMenuGroups(
      overviewModules,
      overviewMenus,
      new Set(roleTrace.role.menuIds.map(idKey)),
      t('menu.moduleUnassigned'),
    )
  }, [roleTrace, overviewModules, overviewMenus, t])

  useEffect(() => {
    const next = new Set<string>()
    if (focus?.kind === 'user' && userTrace) {
      const roles = userTrace.roles
      if (roles.length <= 2) {
        for (const r of roles) next.add(`role:${idKey(r.roleId)}`)
      } else {
        const firstActive = roles.find((r) => r.enabled) ?? roles[0]
        if (firstActive) next.add(`role:${idKey(firstActive.roleId)}`)
      }
    } else if (focus?.kind === 'role' && roleTrace) {
      const firstMod = roleModuleBranches[0]
      if (firstMod) next.add(`rmod:${firstMod.moduleKey}`)
    }
    setExpandedKeys(next)
  }, [focus?.kind, focus?.id, userTrace, roleTrace, roleModuleBranches])

  const toggleKey = (key: string) => {
    setExpandedKeys((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }

  const scopeLabel = (scopeType?: DataScopeType | null): string => {
    if (scopeType === DataScopeType.All) return t('role.scope.all')
    if (scopeType === DataScopeType.Org) return t('role.scope.org')
    if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
    if (scopeType === DataScopeType.Self) return t('role.scope.self')
    if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
    return t('role.scope.unconfigured')
  }

  const userMenuSourceRoles = useMemo(() => {
    const map = new Map<string, string[]>()
    if (!userTrace) return map
    for (const r of userTrace.roles) {
      if (!r.enabled) continue
      for (const mid of r.grantedMenuIds) {
        const k = idKey(mid)
        const list = map.get(k)
        if (list) list.push(r.name)
        else map.set(k, [r.name])
      }
    }
    return map
  }, [userTrace])

  const enabledActionMenuIds = useMemo(() => buildEnabledActionMenuSet(overviewMenus), [overviewMenus])

  const userRoleBranches = useMemo(() => {
    if (!userTrace) return []
    return userTrace.roles.map((r) => ({
      roleId: r.roleId,
      key: `role:${idKey(r.roleId)}`,
      name: r.name,
      code: r.code,
      enabled: r.enabled,
      expiresAt: r.expiresAt ?? null,
      scopeType: r.scopeType,
      grantedCount: countEffectiveRoleMenus(r.grantedMenuIds, enabledActionMenuIds),
      modules: buildRoleMenuGroups(
        overviewModules,
        overviewMenus,
        new Set(r.grantedMenuIds.map(idKey)),
        t('menu.moduleUnassigned'),
      ),
    }))
  }, [userTrace, overviewModules, overviewMenus, enabledActionMenuIds, t])

  const superAdminModules = useMemo(() => {
    if (!userTrace?.user.isSuperAdmin) return []
    return buildRoleMenuGroups(overviewModules, overviewMenus, enabledActionMenuIds, t('menu.moduleUnassigned'))
  }, [userTrace, overviewModules, overviewMenus, enabledActionMenuIds, t])

  const roleHolderTruncation = useMemo(
    () =>
      roleTrace
        ? computeHolderTruncation(roleTrace.totalHolderCount, roleTrace.hiddenHolderCount, roleTrace.holders.length)
        : { visibleTotal: 0, truncated: false },
    [roleTrace],
  )

  const menuReverseBranches = useMemo(() => {
    if (!menuTrace) return []
    return menuTrace.grantingRoles.map((r) => {
      const rk = idKey(r.id)
      const holders = menuTrace.holders.filter(
        (u) =>
          u.activeRoleIds.some((id) => idKey(id) === rk) ||
          u.disabledRoleIds.some((id) => idKey(id) === rk),
      )
      return {
        id: r.id,
        name: r.name,
        code: r.code,
        enabled: r.enabled,
        scopeType: r.scopeType,
        activeHolderCount: r.activeHolderCount,
        holders,
      }
    })
  }, [menuTrace])

  const menuHolderTruncation = useMemo(
    () =>
      menuTrace
        ? computeHolderTruncation(
            menuTrace.totalActiveHolderCount,
            menuTrace.hiddenHolderCount,
            menuTrace.holders.length,
          )
        : { visibleTotal: 0, truncated: false },
    [menuTrace],
  )

  const menuRoleTooltip = (menuId: ApiId) => {
    const roles = userMenuSourceRoles.get(idKey(menuId)) ?? []
    if (roles.length > 1) return t('permissionInsight.graph.sharedByRoles', { roles: roles.join('、') })
    return t('permissionInsight.graph.soleRoleTip')
  }

  const sharedCount = (menuId: ApiId) => (userMenuSourceRoles.get(idKey(menuId)) ?? []).length

  if (!focus) {
    return (
      <div className="pi-empty-pad">
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.graph.pickEmpty')} />
      </div>
    )
  }

  if (focus.kind === 'user' && userTrace) {
    const canExpandAll = userRoleBranches.length > 1
    const allExpanded = canExpandAll && userRoleBranches.every((r) => expandedKeys.has(r.key))

    return (
      <div className="pi-tree-canvas">
        {canExpandAll && (
          <div className="pi-canvas-actions">
            <Button
              size="small"
              type="text"
              onClick={() =>
                setExpandedKeys(allExpanded ? new Set() : new Set(userRoleBranches.map((r) => r.key)))
              }
            >
              {allExpanded ? t('permissionInsight.collapseAll') : t('permissionInsight.expandAll')}
            </Button>
          </div>
        )}

        <div className="pi-rtree-root-row">
          <div className={`pi-node-box pi-root-node${!userTrace.user.enabled ? ' disabled' : ''}`}>
            <div className="pi-node-head">
              <AppIcon icon="ph:user-circle-duotone" size={18} className="pi-icon-primary" />
              <span className="pi-node-title">{userTrace.user.name}</span>
            </div>
            <div className="pi-node-sub">
              {userTrace.user.account}
              {userTrace.user.orgName ? ` · ${userTrace.user.orgName}` : ''}
            </div>
          </div>

          <div className="pi-rtree-stem" />

          <div className="pi-rtree-children">
            {userTrace.user.isSuperAdmin && (
              <div className="pi-rtree-branch">
                <div className="pi-branch-row">
                  <div className="pi-node-box pi-super-node">
                    <div className="pi-node-head">
                      <AppIcon icon="ph:shield-check-duotone" size={16} className="pi-icon-warning" />
                      <span className="pi-node-title">{t('permissionInsight.graph.superAdminNode')}</span>
                    </div>
                    <div className="pi-node-sub">{t('permissionInsight.graph.superAdminScope')}</div>
                  </div>

                  {superAdminModules.length > 0 && (
                    <>
                      <div className="pi-rtree-stem" />
                      <div className="pi-rtree-children">
                        {superAdminModules.map((mod) => (
                          <div key={mod.moduleKey} className="pi-rtree-branch">
                            <button
                              type="button"
                              className="pi-node-box pi-leaf-action-node"
                              onClick={() => onOpenDetailModule(mod.moduleKey)}
                            >
                              <span className="pi-node-title">{mod.moduleTitle}</span>
                              <span className="pi-node-meta">
                                {t('permissionInsight.graph.modulesCount', {
                                  pages: mod.pageCount,
                                  buttons: mod.buttonCount,
                                })}
                              </span>
                            </button>
                          </div>
                        ))}
                      </div>
                    </>
                  )}
                </div>
              </div>
            )}

            {!userTrace.user.isSuperAdmin && userRoleBranches.length === 0 && (
              <div className="pi-rtree-branch">
                <div className="pi-node-box pi-empty-node">
                  <div className="pi-node-title">{t('permissionInsight.graph.noRolesNode')}</div>
                  <div className="pi-node-sub">{t('permissionInsight.graph.noRolesSub')}</div>
                </div>
              </div>
            )}

            {userRoleBranches.map((role) => {
              const open = expandedKeys.has(role.key)
              return (
                <div key={role.key} className="pi-rtree-branch">
                  <div className="pi-branch-row">
                    <div className={`pi-node-box pi-role-node${!role.enabled ? ' disabled' : ''}`}>
                      <button type="button" className="pi-role-toggle-btn" onClick={() => toggleKey(role.key)}>
                        <span className="pi-chevron">{open ? '▾' : '▸'}</span>
                        <AppIcon icon="ph:shield-check-duotone" size={15} className="pi-icon-primary" />
                        <span className="pi-node-title">{role.name}</span>
                      </button>
                      <div className="pi-role-node-right">
                        <Tag variant="filled" style={{ marginInlineEnd: 0 }}>
                          {scopeLabel(role.scopeType)}
                        </Tag>
                        {role.expiresAt && (
                          <Tag variant="filled" color="warning" style={{ marginInlineEnd: 0 }}>
                            {t('permissionInsight.tempRoleUntil', { time: formatExpiry(role.expiresAt) })}
                          </Tag>
                        )}
                        {!role.enabled && (
                          <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                            {t('permissionInsight.graph.disabled')}
                          </Tag>
                        )}
                        <span className="pi-node-meta">
                          {t('permissionInsight.sidebar.permsCount', { count: role.grantedCount })}
                        </span>
                        {canInspectRole && (
                          <Button
                            type="text"
                            size="small"
                            title={t('permissionInsight.graph.viewRole')}
                            icon={<AppIcon icon="ph:arrow-square-out-duotone" size={14} />}
                            onClick={(e) => {
                              e.stopPropagation()
                              onSelectRole(role.roleId)
                            }}
                          />
                        )}
                      </div>
                    </div>

                    {open && (
                      <>
                        <div className="pi-rtree-stem" />
                        <div className="pi-rtree-children">
                          {role.modules.length === 0 ? (
                            <div className="pi-rtree-branch">
                              <div className="pi-node-box pi-empty-node">
                                {t('permissionInsight.graph.noGrantsNode')}
                              </div>
                            </div>
                          ) : (
                            role.modules.map((mod) => (
                              <div key={mod.moduleKey} className="pi-rtree-branch">
                                <div className="pi-mod-card">
                                  <div className="pi-mod-card-head">
                                    <span className="pi-mod-card-title">{mod.moduleTitle}</span>
                                    <span className="pi-node-meta">
                                      {t('permissionInsight.graph.modulesCount', {
                                        pages: mod.pageCount,
                                        buttons: mod.buttonCount,
                                      })}
                                    </span>
                                  </div>

                                  {mod.directButtons.length > 0 && (
                                    <div className="pi-pill-wrap">
                                      {mod.directButtons.map((btn) => (
                                        <Tooltip
                                          key={idKey(btn.id)}
                                          title={
                                            <div>
                                              <div className="pi-mono">{btn.permission || btn.title}</div>
                                              <div>{menuRoleTooltip(btn.id)}</div>
                                            </div>
                                          }
                                        >
                                          <button
                                            type="button"
                                            className={`pi-leaf-pill${!btn.enabled ? ' disabled' : ''}`}
                                            onClick={() => canInspectMenu && onSelectMenu(btn.id)}
                                          >
                                            <span>{btn.title}</span>
                                            {!btn.enabled && (
                                              <span className="pi-disabled-tag">
                                                {t('permissionInsight.graph.disabled')}
                                              </span>
                                            )}
                                            {sharedCount(btn.id) > 1 && (
                                              <span className="pi-shared-mark">×{sharedCount(btn.id)}</span>
                                            )}
                                          </button>
                                        </Tooltip>
                                      ))}
                                    </div>
                                  )}

                                  {mod.pages.map((page) => (
                                    <div key={idKey(page.menu.id)} className="pi-leaf-page-row">
                                      <button
                                        type="button"
                                        className={`pi-leaf-page-btn${!page.menu.enabled ? ' disabled' : ''}`}
                                        onClick={() => canInspectMenu && onSelectMenu(page.menu.id)}
                                      >
                                        {page.menu.icon && <AppIcon icon={page.menu.icon} size={14} />}
                                        <span>{page.menu.title}</span>
                                        {!page.menu.enabled && (
                                          <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                                            {t('permissionInsight.graph.disabled')}
                                          </Tag>
                                        )}
                                        {sharedCount(page.menu.id) > 1 && (
                                          <span className="pi-shared-mark">×{sharedCount(page.menu.id)}</span>
                                        )}
                                      </button>
                                      {page.buttons.length > 0 && (
                                        <div className="pi-pill-wrap">
                                          {page.buttons.map((btn) => (
                                            <Tooltip
                                              key={idKey(btn.id)}
                                              title={
                                                <div>
                                                  <div className="pi-mono">{btn.permission || btn.title}</div>
                                                  <div>{menuRoleTooltip(btn.id)}</div>
                                                </div>
                                              }
                                            >
                                              <button
                                                type="button"
                                                className={`pi-leaf-pill${btn.isHighSensitivity ? ' sensitive' : ''}${!btn.enabled ? ' disabled' : ''}`}
                                                onClick={() => canInspectMenu && onSelectMenu(btn.id)}
                                              >
                                                <span>{btn.title}</span>
                                                {!btn.enabled && (
                                                  <span className="pi-disabled-tag">
                                                    {t('permissionInsight.graph.disabled')}
                                                  </span>
                                                )}
                                                {sharedCount(btn.id) > 1 && (
                                                  <span className="pi-shared-mark">×{sharedCount(btn.id)}</span>
                                                )}
                                              </button>
                                            </Tooltip>
                                          ))}
                                        </div>
                                      )}
                                    </div>
                                  ))}
                                </div>
                              </div>
                            ))
                          )}
                        </div>
                      </>
                    )}
                  </div>
                </div>
              )
            })}
          </div>
        </div>
      </div>
    )
  }

  if (focus.kind === 'role' && roleTrace) {
    const canExpandAll = roleModuleBranches.length > 1
    const allExpanded =
      canExpandAll && roleModuleBranches.every((m) => expandedKeys.has(`rmod:${m.moduleKey}`))

    return (
      <div className="pi-tree-canvas">
        {canExpandAll && (
          <div className="pi-canvas-actions">
            <Button
              size="small"
              type="text"
              onClick={() =>
                setExpandedKeys(
                  allExpanded ? new Set() : new Set(roleModuleBranches.map((m) => `rmod:${m.moduleKey}`)),
                )
              }
            >
              {allExpanded ? t('permissionInsight.collapseAll') : t('permissionInsight.expandAll')}
            </Button>
          </div>
        )}

        <div className="pi-rtree-root-row">
          <div className={`pi-node-box pi-root-node${!roleTrace.role.enabled ? ' disabled' : ''}`}>
            <div className="pi-node-head">
              <AppIcon icon="ph:shield-check-duotone" size={18} className="pi-icon-primary" />
              <span className="pi-node-title">{roleTrace.role.name}</span>
            </div>
            <div className="pi-node-sub">
              {roleTrace.role.code} · {scopeLabel(roleTrace.role.scopeType)}
            </div>
          </div>

          <div className="pi-rtree-stem" />

          <div className="pi-rtree-children">
            <div className="pi-rtree-branch">
              <div className="pi-group-card">
                <div className="pi-mod-card-head">
                  <span className="pi-mod-card-title">
                    {t('permissionInsight.graph.holdersTitle', { count: roleTrace.totalHolderCount })}
                  </span>
                  {roleTrace.hiddenHolderCount > 0 && (
                    <span className="pi-footnote-inline">
                      {t('permissionInsight.graph.hiddenHoldersExtra', { count: roleTrace.hiddenHolderCount })}
                    </span>
                  )}
                </div>

                {roleTrace.holders.length === 0 ? (
                  <div className="pi-empty-inline">{t('permissionInsight.graph.noHoldersNode')}</div>
                ) : (
                  <div className="pi-pill-wrap">
                    {roleTrace.holders.map((u) => (
                      <button
                        key={idKey(u.id)}
                        type="button"
                        className={`pi-user-pill${!u.enabled ? ' disabled' : ''}`}
                        onClick={() => canInspectUser && onSelectUser(u.id)}
                      >
                        <AppIcon icon="ph:user-circle-duotone" size={14} />
                        <span>{u.name}</span>
                        <span className="pi-pill-account">{u.account}</span>
                      </button>
                    ))}
                  </div>
                )}
                {roleHolderTruncation.truncated && (
                  <div className="pi-footnote-inline">
                    {t('permissionInsight.graph.truncatedHoldersNote', {
                      shown: roleTrace.holders.length,
                      total: roleHolderTruncation.visibleTotal,
                    })}
                  </div>
                )}
              </div>
            </div>

            {roleModuleBranches.length === 0 ? (
              <div className="pi-rtree-branch">
                <div className="pi-node-box pi-empty-node">{t('permissionInsight.graph.noGrantsNode')}</div>
              </div>
            ) : (
              roleModuleBranches.map((mod) => {
                const modKey = `rmod:${mod.moduleKey}`
                const open = expandedKeys.has(modKey)
                return (
                  <div key={mod.moduleKey} className="pi-rtree-branch">
                    <div className="pi-mod-card">
                      <button type="button" className="pi-mod-toggle-head" onClick={() => toggleKey(modKey)}>
                        <span className="pi-chevron">{open ? '▾' : '▸'}</span>
                        <span className="pi-mod-card-title">{mod.moduleTitle}</span>
                        <span className="pi-node-meta">
                          {t('permissionInsight.graph.modulesCount', {
                            pages: mod.pageCount,
                            buttons: mod.buttonCount,
                          })}
                        </span>
                      </button>

                      {open && (
                        <>
                          {mod.directButtons.length > 0 && (
                            <div className="pi-pill-wrap">
                              {mod.directButtons.map((btn) => (
                                <button
                                  key={idKey(btn.id)}
                                  type="button"
                                  className={`pi-leaf-pill${!btn.enabled ? ' disabled' : ''}`}
                                  onClick={() => canInspectMenu && onSelectMenu(btn.id)}
                                >
                                  <span>{btn.title}</span>
                                  {!btn.enabled && (
                                    <span className="pi-disabled-tag">{t('permissionInsight.graph.disabled')}</span>
                                  )}
                                </button>
                              ))}
                            </div>
                          )}

                          {mod.pages.map((page) => (
                            <div key={idKey(page.menu.id)} className="pi-leaf-page-row">
                              <button
                                type="button"
                                className={`pi-leaf-page-btn${!page.menu.enabled ? ' disabled' : ''}`}
                                onClick={() => canInspectMenu && onSelectMenu(page.menu.id)}
                              >
                                {page.menu.icon && <AppIcon icon={page.menu.icon} size={14} />}
                                <span>{page.menu.title}</span>
                                {!page.menu.enabled && (
                                  <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                                    {t('permissionInsight.graph.disabled')}
                                  </Tag>
                                )}
                              </button>
                              {page.buttons.length > 0 && (
                                <div className="pi-pill-wrap">
                                  {page.buttons.map((btn) => (
                                    <button
                                      key={idKey(btn.id)}
                                      type="button"
                                      className={`pi-leaf-pill${btn.isHighSensitivity ? ' sensitive' : ''}${!btn.enabled ? ' disabled' : ''}`}
                                      onClick={() => canInspectMenu && onSelectMenu(btn.id)}
                                    >
                                      <span>{btn.title}</span>
                                      {!btn.enabled && (
                                        <span className="pi-disabled-tag">{t('permissionInsight.graph.disabled')}</span>
                                      )}
                                    </button>
                                  ))}
                                </div>
                              )}
                            </div>
                          ))}
                        </>
                      )}
                    </div>
                  </div>
                )
              })
            )}
          </div>
        </div>
      </div>
    )
  }

  if (focus.kind === 'menu' && menuTrace) {
    return (
      <div className="pi-tree-canvas">
        <div className="pi-rtree-root-row">
          <div className={`pi-node-box pi-root-node${!menuTrace.menu.enabled ? ' disabled' : ''}`}>
            <div className="pi-node-head">
              <AppIcon icon="ph:check-square-offset-duotone" size={18} className="pi-icon-primary" />
              <span className="pi-node-title">{menuTrace.menu.title}</span>
            </div>
            {(menuTrace.menu.permission || menuTrace.menu.path) && (
              <div className="pi-node-sub pi-mono">
                {menuTrace.menu.permission || menuTrace.menu.path}
              </div>
            )}
          </div>

          <div className="pi-rtree-stem" />

          <div className="pi-rtree-children">
            {menuReverseBranches.length === 0 ? (
              <div className="pi-rtree-branch">
                <div className="pi-node-box pi-empty-node">
                  {t('permissionInsight.graph.noGrantingRoles')}
                </div>
              </div>
            ) : (
              menuReverseBranches.map((role) => (
                <div key={idKey(role.id)} className="pi-rtree-branch">
                  <div className="pi-branch-row">
                    <button
                      type="button"
                      className={`pi-node-box pi-role-node clickable${!role.enabled ? ' disabled' : ''}`}
                      onClick={() => canInspectRole && onSelectRole(role.id)}
                    >
                      <div className="pi-node-head">
                        <AppIcon icon="ph:shield-check-duotone" size={15} className="pi-icon-primary" />
                        <span className="pi-node-title">{role.name}</span>
                        {!role.enabled && (
                          <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                            {t('permissionInsight.graph.disabled')}
                          </Tag>
                        )}
                      </div>
                      <div className="pi-node-sub">
                        {scopeLabel(role.scopeType)} ·{' '}
                        {t('permissionInsight.sidebar.holdersCount', { count: role.activeHolderCount })}
                      </div>
                    </button>

                    <div className="pi-rtree-stem" />

                    <div className="pi-rtree-children">
                      <div className="pi-rtree-branch">
                        {role.holders.length === 0 ? (
                          <div className="pi-node-box pi-empty-node">
                            {t('permissionInsight.graph.noHoldersNode')}
                          </div>
                        ) : (
                          <div className="pi-holder-group-box">
                            {role.holders.map((u) => (
                              <button
                                key={idKey(u.id)}
                                type="button"
                                className={`pi-user-pill${!u.enabled ? ' disabled' : ''}`}
                                onClick={() => canInspectUser && onSelectUser(u.id)}
                              >
                                <AppIcon icon="ph:user-circle-duotone" size={14} />
                                <span>{u.name}</span>
                                <span className="pi-pill-account">{u.account}</span>
                              </button>
                            ))}
                          </div>
                        )}
                      </div>
                    </div>
                  </div>
                </div>
              ))
            )}
          </div>
        </div>

        {(menuTrace.superAdminCount > 0 || menuTrace.hiddenHolderCount > 0 || menuHolderTruncation.truncated) && (
          <div className="pi-tree-footnotes">
            {menuTrace.superAdminCount > 0 && (
              <span>{t('permissionInsight.graph.superAdminExtra', { count: menuTrace.superAdminCount })}</span>
            )}
            {menuTrace.hiddenHolderCount > 0 && (
              <span>
                {t('permissionInsight.graph.hiddenHoldersExtra', { count: menuTrace.hiddenHolderCount })}
              </span>
            )}
            {menuHolderTruncation.truncated && (
              <span>
                {t('permissionInsight.graph.truncatedHoldersNote', {
                  shown: menuTrace.holders.length,
                  total: menuHolderTruncation.visibleTotal,
                })}
              </span>
            )}
          </div>
        )}
      </div>
    )
  }

  return null
}

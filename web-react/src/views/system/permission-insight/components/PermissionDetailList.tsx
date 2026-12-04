import { useCallback, useEffect, useMemo, useState } from 'react'
import { Empty, Input, Select, Switch, Tag, Tooltip } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type InsightOrgNode,
  type InsightRoleSummary,
  type RolePermissionTrace,
  type UserPermissionTrace,
} from '@/types/api'
import {
  buildColoredOrgTree,
  buildFunctionalPermissionTree,
  idKey,
  isDynamicRoleDataScope,
  type ColoredOrgTreeNode,
  type InsightFocus,
} from '../insightModel'

interface PermissionDetailListProps {
  tab: 'detail' | 'dataScope'
  focus: InsightFocus | null
  initialModuleFilter: string
  canInspectMenu: boolean
  overviewModules: InsightModuleNode[]
  overviewMenus: InsightMenuNode[]
  overviewOrgs: InsightOrgNode[]
  overviewRoles: InsightRoleSummary[]
  userTrace: UserPermissionTrace | null
  roleTrace: RolePermissionTrace | null
  onSelectMenu: (id: ApiId) => void
}

const EMPTY_STRING_SET = new Set<string>()

export function PermissionDetailList({
  tab,
  focus,
  initialModuleFilter,
  canInspectMenu,
  overviewModules,
  overviewMenus,
  overviewOrgs,
  overviewRoles,
  userTrace,
  roleTrace,
  onSelectMenu,
}: PermissionDetailListProps) {
  const { t } = useTranslation()
  const [moduleFilter, setModuleFilter] = useState(initialModuleFilter || '__all__')
  const [menuKeyword, setMenuKeyword] = useState('')
  const [showUngranted, setShowUngranted] = useState(false)

  useEffect(() => {
    setModuleFilter(initialModuleFilter || '__all__')
  }, [initialModuleFilter])

  const moduleOptions = useMemo(
    () => [
      { label: t('permissionInsight.detail.moduleAll'), value: '__all__' },
      ...overviewModules.map((m) => ({ label: m.title, value: idKey(m.id) })),
      { label: t('menu.moduleUnassigned'), value: '__unassigned__' },
    ],
    [overviewModules, t],
  )

  const grantedSet = useMemo(() => {
    if (focus?.kind === 'user' && userTrace) {
      const ids = userTrace.user.enabled ? userTrace.effectiveMenuIds : userTrace.assignedMenuIds
      return new Set(ids.map(idKey))
    }
    if (focus?.kind === 'role' && roleTrace) return new Set(roleTrace.role.menuIds.map(idKey))
    return new Set<string>()
  }, [focus, userTrace, roleTrace])

  const roleNamesByMenuId = useMemo(() => {
    const map = new Map<string, string[]>()
    if (focus?.kind === 'user' && userTrace) {
      for (const r of userTrace.roles) {
        if (!r.enabled) continue
        for (const mid of r.grantedMenuIds) {
          const k = idKey(mid)
          const list = map.get(k)
          if (list) list.push(r.name)
          else map.set(k, [r.name])
        }
      }
    } else if (focus?.kind === 'role' && roleTrace) {
      for (const mid of roleTrace.role.menuIds) {
        map.set(idKey(mid), [roleTrace.role.name])
      }
    }
    return map
  }, [focus, userTrace, roleTrace])

  const functionalTree = useMemo(
    () =>
      buildFunctionalPermissionTree({
        modules: overviewModules,
        menus: overviewMenus,
        grantedMenuIds: grantedSet,
        exclusiveMenuIds: EMPTY_STRING_SET,
        highlightedMenuIds: null,
        roleNamesByMenuId,
        moduleFilter,
        keyword: menuKeyword,
        showUngranted,
        onlyHighlightedRole: false,
        unassignedLabel: t('menu.moduleUnassigned'),
      }),
    [
      overviewModules,
      overviewMenus,
      grantedSet,
      roleNamesByMenuId,
      moduleFilter,
      menuKeyword,
      showUngranted,
      t,
    ],
  )

  const ungrantedReason = useMemo(() => {
    if (focus?.kind === 'user' && userTrace) {
      if (!userTrace.user.enabled) return t('permissionInsight.detail.reasonDisabled')
      if (userTrace.user.activeRoleIds.length === 0 && !userTrace.user.isSuperAdmin) {
        return t('permissionInsight.detail.reasonNoRole')
      }
    }
    return t('permissionInsight.detail.reasonNotGranted')
  }, [focus, userTrace, t])

  const roleNameMap = useMemo(
    () => new Map(overviewRoles.map((r) => [idKey(r.id), r.name])),
    [overviewRoles],
  )

  const flatOrgRows = useMemo(() => {
    let tree: ColoredOrgTreeNode[] = []
    if (focus?.kind === 'user' && userTrace) {
      tree = buildColoredOrgTree(overviewOrgs, roleNameMap, userTrace.orgHits, userTrace.isScopeUnrestricted)
    } else if (focus?.kind === 'role' && roleTrace) {
      const r = roleTrace.role
      if (r.scopeType === DataScopeType.All) {
        tree = buildColoredOrgTree(overviewOrgs, roleNameMap, [], true)
      } else if (r.scopeType === DataScopeType.Custom) {
        const hits = r.customOrgIds.map((oid) => ({ orgId: oid, sourceRoleIds: [r.id], ruleKinds: ['Custom'] }))
        tree = buildColoredOrgTree(overviewOrgs, roleNameMap, hits, false)
      } else {
        tree = buildColoredOrgTree(overviewOrgs, roleNameMap, [], false)
      }
    }
    const out: { node: ColoredOrgTreeNode; depth: number }[] = []
    const walk = (nodes: ColoredOrgTreeNode[], depth: number) => {
      for (const n of nodes) {
        out.push({ node: n, depth })
        walk(n.children, depth + 1)
      }
    }
    walk(tree, 0)
    return out
  }, [focus, userTrace, roleTrace, overviewOrgs, roleNameMap])

  const ruleKindLabel = useCallback(
    (rule: string): string => {
      if (rule === 'All') return t('permissionInsight.orgScope.ruleAll')
      if (rule === 'Org') return t('permissionInsight.orgScope.ruleOrg')
      if (rule === 'OrgAndChildren') return t('permissionInsight.orgScope.ruleOrgAndChildren')
      if (rule === 'Self') return t('permissionInsight.orgScope.ruleSelf')
      return t('permissionInsight.orgScope.ruleCustom')
    },
    [t],
  )

  const scopeLabel = useCallback(
    (scopeType?: DataScopeType | null): string => {
      if (scopeType === DataScopeType.All) return t('permissionInsight.orgScope.ruleAll')
      if (scopeType === DataScopeType.Org) return t('permissionInsight.orgScope.ruleOrg')
      if (scopeType === DataScopeType.OrgAndChildren) return t('permissionInsight.orgScope.ruleOrgAndChildren')
      if (scopeType === DataScopeType.Self) return t('permissionInsight.orgScope.ruleSelf')
      if (scopeType === DataScopeType.Custom) return t('permissionInsight.orgScope.ruleCustom')
      return t('permissionInsight.orgScope.unconfigured')
    },
    [t],
  )

  const scopeSummaryText = useMemo(() => {
    if (focus?.kind === 'user' && userTrace) {
      if (userTrace.isScopeUnrestricted) return t('permissionInsight.orgScope.allData')
      const rules = new Set(userTrace.orgHits.flatMap((h) => h.ruleKinds.map(ruleKindLabel)))
      if (rules.size === 0) {
        return userTrace.includeSelf
          ? t('permissionInsight.orgScope.selfOnly')
          : t('permissionInsight.orgScope.unconfigured')
      }
      const base = [...rules].join(' + ')
      return userTrace.includeSelf ? `${base}${t('permissionInsight.orgScope.includeSelfSuffix')}` : base
    }
    if (focus?.kind === 'role' && roleTrace) return scopeLabel(roleTrace.role.scopeType)
    return ''
  }, [focus, userTrace, roleTrace, ruleKindLabel, scopeLabel, t])

  const roleDynamicScopeNote = useMemo(() => {
    if (focus?.kind !== 'role' || !roleTrace) return null
    const scopeType = roleTrace.role.scopeType
    if (!isDynamicRoleDataScope(scopeType)) return null
    if (scopeType === DataScopeType.Org) return t('permissionInsight.orgScope.dynamicRoleOrg')
    if (scopeType === DataScopeType.OrgAndChildren) return t('permissionInsight.orgScope.dynamicRoleOrgAndChildren')
    if (scopeType === DataScopeType.Self) return t('permissionInsight.orgScope.dynamicRoleSelf')
    return t('permissionInsight.orgScope.dynamicRoleUnconfigured')
  }, [focus, roleTrace, t])

  if (tab === 'dataScope') {
    return (
      <div className="pi-scope-wrap">
        <div className="pi-scope-summary">
          <span className="pi-scope-label">{t('permissionInsight.orgScope.effectiveLabel')}：</span>
          <Tag variant="filled" color="processing" style={{ marginInlineEnd: 0 }}>
            {scopeSummaryText}
          </Tag>
        </div>

        {roleDynamicScopeNote ? (
          <div className="pi-inline-note">{roleDynamicScopeNote}</div>
        ) : flatOrgRows.length === 0 ? (
          <div className="pi-empty-pad">
            <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.orgScope.empty')} />
          </div>
        ) : (
          <div className="pi-org-list">
            {flatOrgRows.map(({ node, depth }) => (
              <div
                key={idKey(node.org.id)}
                className={`pi-org-row${node.visible ? ' visible' : ''}`}
                style={{ paddingLeft: depth * 20 + 12 }}
              >
                <span className={`pi-org-dot${node.visible ? ' lit' : ''}`} />
                <span className="pi-org-name">{node.org.name}</span>
                <span className="pi-org-code">{node.org.code}</span>
                <div className="pi-org-right">
                  {node.hitRoles.length > 0 && (
                    <span className="pi-org-source">
                      {node.hitRoles.join('、')} · {node.ruleKinds.map(ruleKindLabel).join(' / ')}
                    </span>
                  )}
                  {node.visible ? (
                    <Tag variant="filled" color="success" style={{ marginInlineEnd: 0 }}>
                      {t('permissionInsight.orgScope.visible')}
                    </Tag>
                  ) : (
                    <span className="pi-org-hidden-text">{t('permissionInsight.orgScope.hidden')}</span>
                  )}
                </div>
              </div>
            ))}
          </div>
        )}
      </div>
    )
  }

  return (
    <div className="pi-detail-wrap">
      <div className="pi-detail-toolbar">
        <Select
          size="small"
          value={moduleFilter}
          options={moduleOptions}
          style={{ width: 150 }}
          onChange={setModuleFilter}
        />
        <Input
          size="small"
          allowClear
          value={menuKeyword}
          prefix={<AppIcon icon="ph:magnifying-glass" size={14} />}
          placeholder={t('permissionInsight.detail.filterPlaceholder')}
          style={{ maxWidth: 280 }}
          onChange={(e) => setMenuKeyword(e.target.value)}
        />
        <label className="pi-toggle-wrap">
          <Switch size="small" checked={showUngranted} onChange={setShowUngranted} />
          <span>{t('permissionInsight.detail.showUngranted')}</span>
        </label>
      </div>

      {focus?.kind === 'user' && userTrace && !userTrace.user.enabled ? (
        <div className="pi-inline-note warning">
          {t('permissionInsight.detail.disabledAssignedNote', { count: userTrace.assignedMenuIds.length })}
        </div>
      ) : (
        focus?.kind === 'user' &&
        userTrace?.user.isSuperAdmin && (
          <div className="pi-inline-note">{t('permissionInsight.detail.superAdminAll')}</div>
        )
      )}

      {functionalTree.length === 0 ? (
        <div className="pi-empty-pad">
          <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.detail.noData')} />
        </div>
      ) : (
        functionalTree.map((mod) => (
          <div key={mod.moduleKey} className="pi-mod-section">
            <div className="pi-mod-heading">{mod.moduleTitle}</div>
            {mod.groups.map((grp, gIdx) => (
              <div key={grp.catalog ? idKey(grp.catalog.id) : `root-${gIdx}`} className="pi-cat-block">
                {grp.catalog && <div className="pi-cat-heading">{grp.catalog.title}</div>}

                {grp.directButtons.length > 0 && (
                  <div className="pi-pill-wrap">
                    {grp.directButtons.map((btn) => (
                      <Tooltip
                        key={idKey(btn.menu.id)}
                        title={
                          <div>
                            <div className="pi-mono">{btn.menu.permission || btn.menu.title}</div>
                            {!btn.menu.enabled && <div>{t('permissionInsight.detail.menuDisabledTip')}</div>}
                            <div>
                              {btn.granted
                                ? t('permissionInsight.detail.grantedBy', {
                                    roles: btn.roleNames.join('、') || t('user.superAdmin'),
                                  })
                                : ungrantedReason}
                            </div>
                          </div>
                        }
                      >
                        <button
                          type="button"
                          className={`pi-perm-chip${btn.granted ? ' granted' : ' ungranted'}${!btn.menu.enabled ? ' disabled' : ''}`}
                          onClick={() => canInspectMenu && onSelectMenu(btn.menu.id)}
                        >
                          <span>{btn.menu.title}</span>
                          {!btn.menu.enabled && <span className="pi-sens-tag">{t('permissionInsight.graph.disabled')}</span>}
                          {btn.roleNames.length > 1 && <span className="pi-shared-mark">×{btn.roleNames.length}</span>}
                        </button>
                      </Tooltip>
                    ))}
                  </div>
                )}

                {grp.pages.map((page) => (
                  <div
                    key={idKey(page.menu.id)}
                    className={`pi-page-row${!page.granted ? ' ungranted' : ''}${!page.menu.enabled ? ' disabled' : ''}`}
                  >
                    <div className="pi-page-row-head">
                      <button
                        type="button"
                        className="pi-page-name-btn"
                        onClick={() => canInspectMenu && onSelectMenu(page.menu.id)}
                      >
                        {page.menu.icon && <AppIcon icon={page.menu.icon} size={14} />}
                        <span>{page.menu.title}</span>
                        {page.menu.path && <span className="pi-page-path">{page.menu.path}</span>}
                      </button>
                      <div className="pi-source-tags">
                        {!page.menu.enabled && (
                          <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                            {t('permissionInsight.graph.disabled')}
                          </Tag>
                        )}
                        {page.roleNames.map((rn) => (
                          <Tag key={rn} variant="filled" style={{ marginInlineEnd: 0 }}>
                            {rn}
                          </Tag>
                        ))}
                        {!page.granted && (
                          <Tag variant="filled" style={{ marginInlineEnd: 0 }}>
                            {t('permissionInsight.detail.ungranted')}
                          </Tag>
                        )}
                      </div>
                    </div>

                    {page.buttons.length > 0 && (
                      <div className="pi-pill-wrap">
                        {page.buttons.map((btn) => (
                          <Tooltip
                            key={idKey(btn.menu.id)}
                            title={
                              <div>
                                <div className="pi-mono">{btn.menu.permission || btn.menu.title}</div>
                                {!btn.menu.enabled && <div>{t('permissionInsight.detail.menuDisabledTip')}</div>}
                                <div>
                                  {btn.granted
                                    ? t('permissionInsight.detail.grantedBy', {
                                        roles: btn.roleNames.join('、') || t('user.superAdmin'),
                                      })
                                    : ungrantedReason}
                                </div>
                              </div>
                            }
                          >
                            <button
                              type="button"
                              className={`pi-perm-chip${btn.granted ? ' granted' : ' ungranted'}${!btn.menu.enabled ? ' disabled' : ''}`}
                              onClick={() => canInspectMenu && onSelectMenu(btn.menu.id)}
                            >
                              <span>{btn.menu.title}</span>
                              {!btn.menu.enabled && (
                                <span className="pi-sens-tag">{t('permissionInsight.graph.disabled')}</span>
                              )}
                              {btn.menu.isHighSensitivity && (
                                <span className="pi-sens-tag">{t('permissionInsight.graph.highSens')}</span>
                              )}
                              {btn.roleNames.length > 1 && (
                                <span className="pi-shared-mark">×{btn.roleNames.length}</span>
                              )}
                            </button>
                          </Tooltip>
                        ))}
                      </div>
                    )}
                  </div>
                ))}
              </div>
            ))}
          </div>
        ))
      )}
    </div>
  )
}

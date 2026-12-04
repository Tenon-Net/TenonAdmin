import { useMemo, useState } from 'react'
import { Button, Empty, Input, Spin, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type InsightRoleSummary,
  type InsightUserItem,
} from '@/types/api'
import {
  buildEnabledActionMenuSet,
  buildMenuSelectorTree,
  countEffectiveRoleMenus,
  idKey,
  type InsightFocus,
  type InsightFocusKind,
} from '../insightModel'

interface TargetSidebarProps {
  mode: InsightFocusKind
  focus: InsightFocus | null
  users: InsightUserItem[]
  usersTotal: number
  usersLoading: boolean
  loadingMoreUsers: boolean
  userFilter: 'all' | 'noRole' | 'overlap'
  userKeyword: string
  roles: InsightRoleSummary[]
  modules: InsightModuleNode[]
  menus: InsightMenuNode[]
  onUserFilterChange: (val: 'all' | 'noRole' | 'overlap') => void
  onUserKeywordChange: (val: string) => void
  onLoadMoreUsers: () => void
  onSelectUser: (id: ApiId) => void
  onSelectRole: (id: ApiId) => void
  onSelectMenu: (id: ApiId) => void
}

export function TargetSidebar({
  mode,
  focus,
  users,
  usersTotal,
  usersLoading,
  loadingMoreUsers,
  userFilter,
  userKeyword,
  roles,
  modules,
  menus,
  onUserFilterChange,
  onUserKeywordChange,
  onLoadMoreUsers,
  onSelectUser,
  onSelectRole,
  onSelectMenu,
}: TargetSidebarProps) {
  const { t } = useTranslation()
  const [roleKeyword, setRoleKeyword] = useState('')
  const [menuKeyword, setMenuKeyword] = useState('')

  const filteredRoles = useMemo(() => {
    const kw = roleKeyword.trim().toLowerCase()
    if (!kw) return roles
    return roles.filter((r) => r.name.toLowerCase().includes(kw) || r.code.toLowerCase().includes(kw))
  }, [roles, roleKeyword])

  const enabledActionMenuIds = useMemo(() => buildEnabledActionMenuSet(menus), [menus])

  const menuSelectorTree = useMemo(
    () => buildMenuSelectorTree(modules, menus, menuKeyword, t('menu.moduleUnassigned')),
    [modules, menus, menuKeyword, t],
  )

  const scopeLabel = (scopeType?: DataScopeType | null): string => {
    if (scopeType === DataScopeType.All) return t('role.scope.all')
    if (scopeType === DataScopeType.Org) return t('role.scope.org')
    if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
    if (scopeType === DataScopeType.Self) return t('role.scope.self')
    if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
    return t('role.scope.unconfigured')
  }

  const isSelected = (kind: InsightFocusKind, id: ApiId) =>
    focus?.kind === kind && idKey(focus.id) === idKey(id)

  return (
    <aside className="pi-sidebar">
      {mode === 'user' && (
        <>
          <div className="pi-sidebar-head">
            <Input
              size="small"
              allowClear
              value={userKeyword}
              prefix={<AppIcon icon="ph:magnifying-glass" size={14} />}
              placeholder={t('permissionInsight.sidebar.userSearch')}
              onChange={(e) => onUserKeywordChange(e.target.value)}
            />
            <div className="pi-filter-row">
              {(['all', 'overlap', 'noRole'] as const).map((key) => (
                <Button
                  key={key}
                  size="small"
                  type={userFilter === key ? 'primary' : 'default'}
                  onClick={() => onUserFilterChange(key)}
                >
                  {key === 'all'
                    ? t('permissionInsight.sidebar.filterAll')
                    : key === 'overlap'
                      ? t('permissionInsight.sidebar.filterOverlap')
                      : t('permissionInsight.sidebar.filterNoRole')}
                </Button>
              ))}
            </div>
          </div>

          <div className="pi-sidebar-body">
            <Spin spinning={usersLoading}>
              {users.length === 0 ? (
                <div className="pi-empty-pad">
                  <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.sidebar.noUsers')} />
                </div>
              ) : (
                users.map((u) => (
                  <button
                    key={idKey(u.id)}
                    type="button"
                    className={`pi-list-item${isSelected('user', u.id) ? ' active' : ''}${!u.enabled ? ' disabled' : ''}`}
                    onClick={() => onSelectUser(u.id)}
                  >
                    <div className="pi-item-top">
                      <span className="pi-item-title">{u.name}</span>
                      {u.isSuperAdmin ? (
                        <Tag variant="filled" color="warning" style={{ marginInlineEnd: 0 }}>
                          {t('user.superAdmin')}
                        </Tag>
                      ) : !u.enabled ? (
                        <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                          {t('permissionInsight.graph.disabled')}
                        </Tag>
                      ) : (
                        <span className="pi-item-count">
                          {t('permissionInsight.sidebar.rolesCount', { count: u.activeRoleIds.length })}
                        </span>
                      )}
                    </div>
                    <div className="pi-item-sub">
                      {u.account}
                      {u.orgName ? ` · ${u.orgName}` : ''}
                    </div>
                  </button>
                ))
              )}
              {users.length < usersTotal && (
                <Button
                  size="small"
                  type="text"
                  block
                  loading={loadingMoreUsers}
                  style={{ marginTop: 4 }}
                  onClick={onLoadMoreUsers}
                >
                  {t('permissionInsight.sidebar.loadMore', { loaded: users.length, total: usersTotal })}
                </Button>
              )}
            </Spin>
          </div>
        </>
      )}

      {mode === 'role' && (
        <>
          <div className="pi-sidebar-head">
            <Input
              size="small"
              allowClear
              value={roleKeyword}
              prefix={<AppIcon icon="ph:magnifying-glass" size={14} />}
              placeholder={t('permissionInsight.sidebar.roleSearch')}
              onChange={(e) => setRoleKeyword(e.target.value)}
            />
          </div>

          <div className="pi-sidebar-body">
            {filteredRoles.length === 0 ? (
              <div className="pi-empty-pad">
                <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.sidebar.noRoles')} />
              </div>
            ) : (
              filteredRoles.map((r) => (
                <button
                  key={idKey(r.id)}
                  type="button"
                  className={`pi-list-item${isSelected('role', r.id) ? ' active' : ''}${!r.enabled ? ' disabled' : ''}`}
                  onClick={() => onSelectRole(r.id)}
                >
                  <div className="pi-item-top">
                    <span className="pi-item-title">{r.name}</span>
                    {!r.enabled ? (
                      <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                        {t('permissionInsight.graph.disabled')}
                      </Tag>
                    ) : (
                      <span className="pi-item-count">
                        {t('permissionInsight.sidebar.holdersCount', { count: r.activeHolderCount })}
                      </span>
                    )}
                  </div>
                  <div className="pi-item-sub">
                    {scopeLabel(r.scopeType)} ·{' '}
                    {t('permissionInsight.sidebar.permsCount', {
                      count: countEffectiveRoleMenus(r.menuIds, enabledActionMenuIds),
                    })}
                  </div>
                </button>
              ))
            )}
          </div>
        </>
      )}

      {mode === 'menu' && (
        <>
          <div className="pi-sidebar-head">
            <Input
              size="small"
              allowClear
              value={menuKeyword}
              prefix={<AppIcon icon="ph:magnifying-glass" size={14} />}
              placeholder={t('permissionInsight.sidebar.menuSearch')}
              onChange={(e) => setMenuKeyword(e.target.value)}
            />
          </div>

          <div className="pi-sidebar-body">
            {menuSelectorTree.length === 0 ? (
              <div className="pi-empty-pad">
                <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.sidebar.noMenus')} />
              </div>
            ) : (
              menuSelectorTree.map((mod) => (
                <div key={mod.moduleKey} className="pi-menu-mod-group">
                  <div className="pi-menu-mod-title">{mod.moduleTitle}</div>

                  {mod.directButtons.map((btn) => (
                    <button
                      key={idKey(btn.id)}
                      type="button"
                      className={`pi-menu-node-btn${isSelected('menu', btn.id) ? ' active' : ''}${!btn.enabled ? ' disabled' : ''}`}
                      onClick={() => onSelectMenu(btn.id)}
                    >
                      <span className="pi-menu-node-name">{btn.title}</span>
                      <span className="pi-menu-node-meta">{btn.grantingRoleCount}</span>
                    </button>
                  ))}

                  {mod.pages.map((page) => (
                    <div key={idKey(page.menu.id)} className="pi-menu-page-block">
                      <button
                        type="button"
                        className={`pi-menu-node-page${isSelected('menu', page.menu.id) ? ' active' : ''}${!page.menu.enabled ? ' disabled' : ''}`}
                        onClick={() => onSelectMenu(page.menu.id)}
                      >
                        {page.menu.icon && <AppIcon icon={page.menu.icon} size={14} />}
                        <span className="pi-menu-node-name">{page.menu.title}</span>
                        <span className="pi-menu-node-meta">{page.menu.grantingRoleCount}</span>
                      </button>

                      {page.buttons.length > 0 && (
                        <div className="pi-menu-btn-children">
                          {page.buttons.map((btn) => (
                            <button
                              key={idKey(btn.id)}
                              type="button"
                              className={`pi-menu-node-btn${isSelected('menu', btn.id) ? ' active' : ''}${!btn.enabled ? ' disabled' : ''}`}
                              onClick={() => onSelectMenu(btn.id)}
                            >
                              <span className="pi-menu-node-name">{btn.title}</span>
                              {btn.isHighSensitivity && <span className="pi-sens-dot" />}
                              <span className="pi-menu-node-meta">{btn.grantingRoleCount}</span>
                            </button>
                          ))}
                        </div>
                      )}
                    </div>
                  ))}
                </div>
              ))
            )}
          </div>
        </>
      )}
    </aside>
  )
}

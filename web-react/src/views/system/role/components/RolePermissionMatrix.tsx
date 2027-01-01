import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Alert, App, Button, Checkbox, Empty, Input, Select, Space, Spin, Switch, Tag } from 'antd'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import { rbacInsightApi, roleApi } from '@/api'
import { useAuthStore, useHasPerm } from '@/stores/auth'
import { translateError } from '@/utils/error'
import { DataScopeType, type ApiId, type PermissionInsightOverview } from '@/types/api'
import { MenuType } from '@/types/menu'
import {
  buildMatrixRelationIndex,
  buildMatrixRows,
  buildModuleOptions,
  collectExpandableMatrixKeys,
  computeMatrixChanges,
  filterVisibleRoles,
  resolveDefaultSelectedRoleKeys,
  toggleMatrixCell,
} from '../matrixModel'
import './role-matrix.css'

interface RolePermissionMatrixProps {
  onDirtyChange?: (dirty: boolean) => void
}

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

function cloneMap(src: Map<string, Set<string>>): Map<string, Set<string>> {
  const next = new Map<string, Set<string>>()
  for (const [k, v] of src.entries()) next.set(k, new Set(v))
  return next
}

export function RolePermissionMatrix({ onDirtyChange }: RolePermissionMatrixProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const navigate = useNavigate()
  const has = useHasPerm()
  const isSuperAdmin = useAuthStore((s) => s.isSuperAdmin)

  const canEdit = isSuperAdmin && has('PUT:/api/v1/sys/role/menus/batch')
  const canInspectRole =
    has('GET:/api/v1/sys/rbac/insight/overview') && has('GET:/api/v1/sys/rbac/insight/role/{id}')

  const [loading, setLoading] = useState(false)
  const [saving, setSaving] = useState(false)
  const [overview, setOverview] = useState<PermissionInsightOverview>(EMPTY_OVERVIEW)
  const [selectedRoleKeys, setSelectedRoleKeys] = useState<string[]>([])
  const [moduleFilter, setModuleFilter] = useState('__all__')
  const [keyword, setKeyword] = useState('')
  const [onlyDiff, setOnlyDiff] = useState(false)
  const [collapsedKeys, setCollapsedKeys] = useState<Set<string>>(() => new Set())
  const [hoverRowKey, setHoverRowKey] = useState<string | null>(null)
  const [hoverRoleKey, setHoverRoleKey] = useState<string | null>(null)

  const [initialByRole, setInitialByRole] = useState<Map<string, Set<string>>>(() => new Map())
  const [draftByRole, setDraftByRole] = useState<Map<string, Set<string>>>(() => new Map())

  const selectedRoleKeysRef = useRef(selectedRoleKeys)
  selectedRoleKeysRef.current = selectedRoleKeys

  const load = useCallback(async () => {
    setLoading(true)
    try {
      const data = await rbacInsightApi.overview()
      setOverview(data)
      const base = new Map<string, Set<string>>()
      for (const r of data.roles) base.set(String(r.id), new Set(r.menuIds.map(String)))
      setInitialByRole(base)
      setDraftByRole(cloneMap(base))

      const validIds = new Set(data.roles.map((r) => String(r.id)))
      const kept = selectedRoleKeysRef.current.filter((k) => validIds.has(k))
      setSelectedRoleKeys(kept.length > 0 ? kept : resolveDefaultSelectedRoleKeys(data.roles))
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setLoading(false)
    }
  }, [message])

  useEffect(() => {
    void load()
  }, [load])

  const rolePickerOptions = useMemo(
    () => overview.roles.map((r) => ({ label: `${r.name} (${r.code})`, value: String(r.id) })),
    [overview.roles],
  )

  const visibleRoles = useMemo(
    () => filterVisibleRoles(overview.roles, selectedRoleKeys),
    [overview.roles, selectedRoleKeys],
  )

  const defaultRoleKeys = useMemo(() => resolveDefaultSelectedRoleKeys(overview.roles), [overview.roles])

  const isRoleSelectionCustomized = useMemo(() => {
    if (selectedRoleKeys.length !== defaultRoleKeys.length) return true
    return selectedRoleKeys.some((k, idx) => k !== defaultRoleKeys[idx])
  }, [selectedRoleKeys, defaultRoleKeys])

  const moduleOptions = useMemo(
    () => buildModuleOptions(overview.modules, t('role.matrixModuleAll'), t('menu.moduleUnassigned')),
    [overview.modules, t],
  )

  const relationIndex = useMemo(() => buildMatrixRelationIndex(overview.menus), [overview.menus])

  const rows = useMemo(
    () =>
      buildMatrixRows({
        menus: overview.menus,
        roles: visibleRoles,
        draftByRole,
        moduleFilter,
        keyword,
        onlyDiff: onlyDiff && visibleRoles.length >= 2,
        collapsedKeys,
      }),
    [overview.menus, visibleRoles, draftByRole, moduleFilter, keyword, onlyDiff, collapsedKeys],
  )

  const changes = useMemo(
    () => computeMatrixChanges(overview.roles, overview.menus, initialByRole, draftByRole),
    [overview.roles, overview.menus, initialByRole, draftByRole],
  )

  const isDirty = changes.items.length > 0
  useEffect(() => {
    onDirtyChange?.(isDirty)
  }, [isDirty, onDirtyChange])

  useEffect(() => () => {
    onDirtyChange?.(false)
  }, [onDirtyChange])

  const dirtyRoleKeys = useMemo(
    () => new Set(changes.items.map((item) => String(item.roleId))),
    [changes.items],
  )

  const allExpandableKeys = useMemo(
    () =>
      collectExpandableMatrixKeys({
        menus: overview.menus,
        roles: visibleRoles,
        draftByRole,
        moduleFilter,
        keyword,
        onlyDiff: onlyDiff && visibleRoles.length >= 2,
      }),
    [overview.menus, visibleRoles, draftByRole, moduleFilter, keyword, onlyDiff],
  )

  const allCollapsed =
    allExpandableKeys.size > 0 && !rows.some((r) => r.expandable && !collapsedKeys.has(r.key))

  const toggleExpandAll = () => {
    setCollapsedKeys(allCollapsed ? new Set() : new Set(allExpandableKeys))
  }

  const toggleRowCollapse = (key: string) => {
    setCollapsedKeys((cur) => {
      const next = new Set(cur)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }

  const isChecked = (roleId: ApiId, menuKey: string) => draftByRole.get(String(roleId))?.has(menuKey) ?? false

  const isCellDirty = (roleId: ApiId, menuKey: string) => {
    const rk = String(roleId)
    const initVal = initialByRole.get(rk)?.has(menuKey) ?? false
    const draftVal = draftByRole.get(rk)?.has(menuKey) ?? false
    return initVal !== draftVal
  }

  const onToggleCell = (roleId: ApiId, menuKey: string, checked: boolean) => {
    if (!canEdit) return
    const rk = String(roleId)
    setDraftByRole((cur) => {
      const next = new Map(cur)
      next.set(rk, toggleMatrixCell(cur.get(rk) ?? new Set(), menuKey, checked, relationIndex))
      return next
    })
  }

  const discardChanges = () => setDraftByRole(cloneMap(initialByRole))

  const saveChanges = async () => {
    if (!canEdit || changes.items.length === 0) return
    setSaving(true)
    try {
      const roleCount = changes.items.length
      await roleApi.setMenusBatch(changes.items)
      message.success(t('role.matrixSaved', { roles: roleCount }))
      await load()
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setSaving(false)
    }
  }

  const scopeText = (scopeType?: DataScopeType | null) => {
    if (scopeType === DataScopeType.All) return t('role.scope.all')
    if (scopeType === DataScopeType.Org) return t('role.scope.org')
    if (scopeType === DataScopeType.OrgAndChildren) return t('role.scope.orgAndChildren')
    if (scopeType === DataScopeType.Self) return t('role.scope.self')
    if (scopeType === DataScopeType.Custom) return t('role.scope.custom')
    return t('role.scope.unconfigured')
  }

  return (
    <div className="role-matrix-wrap">
      <div className="role-matrix-toolbar">
        <Select
          mode="multiple"
          size="small"
          allowClear
          maxTagCount="responsive"
          showSearch={{ optionFilterProp: 'label' }}
          value={selectedRoleKeys}
          options={rolePickerOptions}
          placeholder={t('role.matrixRolePickerPlaceholder')}
          className="role-matrix-picker"
          onChange={setSelectedRoleKeys}
        />
        {overview.roles.length > 0 && (
          <span className="role-matrix-count-hint">
            {t('role.matrixSelectedCount', { selected: visibleRoles.length, total: overview.roles.length })}
          </span>
        )}
        {isRoleSelectionCustomized && (
          <Button size="small" type="text" onClick={() => setSelectedRoleKeys([...defaultRoleKeys])}>
            {t('role.matrixResetRoles')}
          </Button>
        )}

        <span className="role-matrix-sep" />

        <Select size="small" value={moduleFilter} onChange={setModuleFilter} options={moduleOptions} style={{ width: 150 }} />
        <Input
          size="small"
          allowClear
          value={keyword}
          onChange={(e) => setKeyword(e.target.value)}
          placeholder={t('role.matrixSearchPlaceholder')}
          prefix={<AppIcon icon="ph:magnifying-glass" size={14} />}
          style={{ width: 220 }}
        />
        <Space size={6} className={visibleRoles.length < 2 ? 'role-matrix-diff-disabled' : undefined}>
          <Switch size="small" checked={onlyDiff} disabled={visibleRoles.length < 2} onChange={setOnlyDiff} />
          <span style={{ fontSize: 'var(--font-size-sm)' }}>{t('role.matrixOnlyDiff')}</span>
        </Space>
        <Button size="small" type="text" disabled={allExpandableKeys.size === 0} onClick={toggleExpandAll}>
          {allCollapsed ? t('role.matrixExpandAll') : t('role.matrixCollapseAll')}
        </Button>
      </div>

      {!canEdit && <Alert type="info" showIcon title={t('role.matrixReadonlyHint')} />}

      <Spin spinning={loading}>
        {visibleRoles.length === 0 ? (
          <Empty description={t('role.matrixPickRolesEmpty')} style={{ padding: '48px 0' }} />
        ) : rows.length === 0 ? (
          <Empty description={t('role.matrixNoMatch')} style={{ padding: '48px 0' }} />
        ) : (
          <div className="role-matrix-scroll">
            <table className="role-matrix-table">
              <thead>
                <tr>
                  <th className="role-matrix-sticky role-matrix-corner">{t('role.matrixMenuCol')}</th>
                  {visibleRoles.map((r) => {
                    const rk = String(r.id)
                    return (
                      <th
                        key={rk}
                        className={`role-matrix-col-head${hoverRoleKey === rk ? ' col-hover' : ''}${!r.enabled ? ' role-disabled' : ''}`}
                        onMouseEnter={() => setHoverRoleKey(rk)}
                        onMouseLeave={() => setHoverRoleKey(null)}
                      >
                        <div className="role-matrix-head-box">
                          <div className="role-matrix-head-top">
                            {canInspectRole ? (
                              <button
                                type="button"
                                className="role-matrix-head-link"
                                title={t('role.matrixInspectRole')}
                                onClick={() => navigate(`/system/permission-insight?focus=role:${rk}`)}
                              >
                                <span>{r.name}</span>
                                {dirtyRoleKeys.has(rk) && <span className="role-matrix-dirty-dot" />}
                              </button>
                            ) : (
                              <span className="role-matrix-head-static">
                                <span>{r.name}</span>
                                {dirtyRoleKeys.has(rk) && <span className="role-matrix-dirty-dot" />}
                              </span>
                            )}
                            {visibleRoles.length > 1 && (
                              <button
                                type="button"
                                className="role-matrix-remove-col"
                                title={t('role.matrixRemoveRoleCol')}
                                aria-label={t('role.matrixRemoveRoleCol')}
                                onClick={() => setSelectedRoleKeys((cur) => cur.filter((k) => k !== rk))}
                              >
                                ×
                              </button>
                            )}
                          </div>
                          <div className="role-matrix-head-meta">
                            <Tag variant="filled" style={{ marginInlineEnd: 0 }}>
                              {scopeText(r.scopeType)}
                            </Tag>
                            <span className="role-matrix-holders">{t('role.matrixHoldersCount', { count: r.holderCount })}</span>
                          </div>
                        </div>
                      </th>
                    )
                  })}
                </tr>
              </thead>
              <tbody>
                {rows.map((row) => (
                  <tr
                    key={row.key}
                    className={`${hoverRowKey === row.key ? 'row-hover ' : ''}${row.hasDiff ? 'row-diff' : ''}`.trim() || undefined}
                    onMouseEnter={() => setHoverRowKey(row.key)}
                    onMouseLeave={() => setHoverRowKey(null)}
                  >
                    <td className="role-matrix-sticky role-matrix-menu-cell">
                      <div className="role-matrix-menu-wrap" style={{ paddingLeft: row.depth * 18 + 8 }}>
                        <div className="role-matrix-menu-main">
                          {row.expandable ? (
                            <button
                              type="button"
                              className="role-matrix-collapse-btn"
                              aria-expanded={!collapsedKeys.has(row.key)}
                              aria-label={row.menu.title}
                              onClick={() => toggleRowCollapse(row.key)}
                            >
                              <span>{collapsedKeys.has(row.key) ? '▸' : '▾'}</span>
                            </button>
                          ) : (
                            <span className="role-matrix-collapse-spacer" />
                          )}
                          <Tag
                            variant="filled"
                            color={row.menu.type === MenuType.Catalog ? 'blue' : row.menu.type === MenuType.Menu ? 'green' : 'default'}
                            style={{ marginInlineEnd: 0 }}
                          >
                            {row.menu.type === MenuType.Catalog ? t('menu.typeCatalog') : row.menu.type === MenuType.Menu ? t('menu.typeMenu') : t('menu.typeButton')}
                          </Tag>
                          <span className="role-matrix-title">{row.menu.title}</span>
                        </div>
                        {row.menu.permission && <div className="role-matrix-perm">{row.menu.permission}</div>}
                      </div>
                    </td>
                    {visibleRoles.map((r) => {
                      const rk = String(r.id)
                      const checked = isChecked(r.id, row.key)
                      const dirty = isCellDirty(r.id, row.key)
                      return (
                        <td
                          key={`${row.key}:${rk}`}
                          className={`role-matrix-cell${hoverRoleKey === rk ? ' col-hover' : ''}${checked ? ' cell-checked' : ''}${dirty ? ' cell-dirty' : ''}`}
                          onMouseEnter={() => setHoverRoleKey(rk)}
                          onMouseLeave={() => setHoverRoleKey(null)}
                        >
                          <Checkbox
                            checked={checked}
                            disabled={!canEdit}
                            onChange={(e) => onToggleCell(r.id, row.key, e.target.checked)}
                          />
                        </td>
                      )
                    })}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Spin>

      {changes.items.length > 0 && (
        <div className="role-matrix-unsaved">
          <span style={{ fontWeight: 500 }}>
            {t('role.matrixUnsavedBar', { changes: changes.changedCellCount, roles: changes.items.length })}
          </span>
          <Space>
            <Button size="small" disabled={saving} onClick={discardChanges}>{t('role.matrixDiscard')}</Button>
            <Button size="small" type="primary" loading={saving} onClick={() => void saveChanges()}>{t('role.matrixSave')}</Button>
          </Space>
        </div>
      )}
    </div>
  )
}

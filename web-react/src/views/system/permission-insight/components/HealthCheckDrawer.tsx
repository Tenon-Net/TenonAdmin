import { useEffect, useMemo, useState } from 'react'
import { Drawer, Empty, Spin, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { rbacInsightApi } from '@/api'
import type {
  ApiId,
  InsightMenuNode,
  InsightRoleSummary,
  InsightUserItem,
  PermissionInsightOverview,
} from '@/types/api'
import { idKey, type HealthFindingKey, type InsightFocusKind } from '../insightModel'

interface HealthCheckDrawerProps {
  open: boolean
  health: PermissionInsightOverview['health']
  roles: InsightRoleSummary[]
  menus: InsightMenuNode[]
  canUserMode: boolean
  canInspectRole: boolean
  canInspectMenu: boolean
  onClose: () => void
  onLocate: (kind: InsightFocusKind, id: ApiId) => void
  onFilterUsers: (filter: 'overlap' | 'noRole') => void
}

interface CheckGroup {
  key: HealthFindingKey
  title: string
  color: 'warning' | 'error' | 'processing'
  count: number
  canLocate: boolean
  userFilterAction?: 'overlap' | 'noRole'
  items: { kind: InsightFocusKind; id: ApiId; label: string; sub: string }[]
}

export function HealthCheckDrawer({
  open,
  health,
  roles,
  menus,
  canUserMode,
  canInspectRole,
  canInspectMenu,
  onClose,
  onLocate,
  onFilterUsers,
}: HealthCheckDrawerProps) {
  const { t } = useTranslation()
  const [loadingUsers, setLoadingUsers] = useState(false)
  const [overlapUsers, setOverlapUsers] = useState<InsightUserItem[]>([])
  const [noRoleUsers, setNoRoleUsers] = useState<InsightUserItem[]>([])

  useEffect(() => {
    if (!open) return
    if (!canUserMode) {
      setOverlapUsers([])
      setNoRoleUsers([])
      return
    }
    if (health.overlapUsersCount === 0 && health.usersWithoutRoleCount === 0) {
      setOverlapUsers([])
      setNoRoleUsers([])
      return
    }
    let active = true
    setLoadingUsers(true)
    ;(async () => {
      try {
        const [overlapRes, noRoleRes] = await Promise.all([
          health.overlapUsersCount > 0
            ? rbacInsightApi.users({ page: 1, pageSize: 30, filter: 'overlap' })
            : Promise.resolve(null),
          health.usersWithoutRoleCount > 0
            ? rbacInsightApi.users({ page: 1, pageSize: 30, filter: 'noRole' })
            : Promise.resolve(null),
        ])
        if (!active) return
        setOverlapUsers(overlapRes?.items ?? [])
        setNoRoleUsers(noRoleRes?.items ?? [])
      } catch {
        if (!active) return
        setOverlapUsers([])
        setNoRoleUsers([])
      } finally {
        if (active) setLoadingUsers(false)
      }
    })()
    return () => {
      active = false
    }
  }, [open, canUserMode, health.overlapUsersCount, health.usersWithoutRoleCount])

  const groups = useMemo<CheckGroup[]>(() => {
    const unusedRoleSet = new Set(health.unusedRoleIds.map(idKey))
    const orphanMenuSet = new Set(health.orphanMenuIds.map(idKey))
    const missingPermSet = new Set(health.buttonsWithoutPermissionIds.map(idKey))
    const highSensSet = new Set(health.highSensitivityMenuIds.map(idKey))

    const list: CheckGroup[] = [
      {
        key: 'unusedRoles',
        title: t('permissionInsight.health.unusedRoles'),
        color: 'warning',
        count: health.unusedRoleIds.length,
        canLocate: canInspectRole,
        items: roles
          .filter((r) => unusedRoleSet.has(idKey(r.id)))
          .map((r) => ({ kind: 'role', id: r.id, label: r.name, sub: r.code })),
      },
      {
        key: 'overlapUsers',
        title: t('permissionInsight.health.overlapUsers'),
        color: 'processing',
        count: health.overlapUsersCount,
        canLocate: canUserMode,
        userFilterAction: 'overlap',
        items: overlapUsers.map((u) => ({ kind: 'user', id: u.id, label: u.name, sub: u.account })),
      },
      {
        key: 'noRoleUsers',
        title: t('permissionInsight.health.noRoleUsers'),
        color: 'warning',
        count: health.usersWithoutRoleCount,
        canLocate: canUserMode,
        userFilterAction: 'noRole',
        items: noRoleUsers.map((u) => ({ kind: 'user', id: u.id, label: u.name, sub: u.account })),
      },
      {
        key: 'orphanMenus',
        title: t('permissionInsight.health.orphanMenus'),
        color: 'warning',
        count: health.orphanMenuIds.length,
        canLocate: canInspectMenu,
        items: menus
          .filter((m) => orphanMenuSet.has(idKey(m.id)))
          .slice(0, 30)
          .map((m) => ({ kind: 'menu', id: m.id, label: m.title, sub: m.permission || m.path || '' })),
      },
      {
        key: 'missingPermButtons',
        title: t('permissionInsight.health.missingPermButtons'),
        color: 'warning',
        count: health.buttonsWithoutPermissionIds.length,
        canLocate: canInspectMenu,
        items: menus
          .filter((m) => missingPermSet.has(idKey(m.id)))
          .slice(0, 30)
          .map((m) => ({ kind: 'menu', id: m.id, label: m.title, sub: m.path || '' })),
      },
      {
        key: 'highSensitivity',
        title: t('permissionInsight.health.highSensitivity'),
        color: 'error',
        count: health.highSensitivityMenuIds.length,
        canLocate: canInspectMenu,
        items: menus
          .filter((m) => highSensSet.has(idKey(m.id)))
          .map((m) => ({ kind: 'menu', id: m.id, label: m.title, sub: m.permission })),
      },
    ]
    return list.filter((g) => g.count > 0)
  }, [health, roles, menus, overlapUsers, noRoleUsers, canUserMode, canInspectRole, canInspectMenu, t])

  return (
    <Drawer
      open={open}
      title={t('permissionInsight.healthDrawerTitle')}
      size={420}
      onClose={onClose}
      styles={{ body: { padding: 16 } }}
    >
      <Spin spinning={loadingUsers}>
        {groups.length === 0 ? (
          <div className="pi-empty-pad">
            <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('permissionInsight.health.allClear')} />
          </div>
        ) : (
          <div className="pi-check-groups">
            {groups.map((grp) => (
              <div key={grp.key} className="pi-check-group">
                <div className="pi-check-head">
                  <span className="pi-check-title">{grp.title}</span>
                  <Tag variant="filled" color={grp.color} style={{ marginInlineEnd: 0 }}>
                    {grp.count}
                  </Tag>
                </div>
                <div className="pi-check-items">
                  {grp.items.map((item) => (
                    <button
                      key={`${item.kind}:${idKey(item.id)}`}
                      type="button"
                      className={`pi-check-item${!grp.canLocate ? ' readonly' : ''}`}
                      onClick={() => {
                        if (!grp.canLocate) return
                        onLocate(item.kind, item.id)
                        onClose()
                      }}
                    >
                      <span className="pi-check-label">{item.label}</span>
                      {item.sub && <span className="pi-check-sub">{item.sub}</span>}
                    </button>
                  ))}
                  {grp.userFilterAction && grp.canLocate && grp.count > grp.items.length && (
                    <button
                      type="button"
                      className="pi-check-item action-more"
                      onClick={() => {
                        onFilterUsers(grp.userFilterAction!)
                        onClose()
                      }}
                    >
                      <span className="pi-check-label">{t('permissionInsight.graph.viewDetail')}</span>
                    </button>
                  )}
                </div>
                {!grp.userFilterAction && grp.count > grp.items.length && (
                  <div className="pi-footnote-inline">
                    {t('permissionInsight.health.truncatedListNote', {
                      shown: grp.items.length,
                      total: grp.count,
                    })}
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </Spin>
    </Drawer>
  )
}

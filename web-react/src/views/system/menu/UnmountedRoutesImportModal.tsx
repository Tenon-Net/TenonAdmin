import { useEffect, useMemo, useRef, useState } from 'react'
import { Alert, App, Button, Checkbox, Empty, Input, InputNumber, Select, Space, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import { FormContainer } from '@/components/FormContainer'
import { useHasPerm } from '@/stores/auth'
import { menuApi } from '@/api'
import { translateError } from '@/utils/error'
import { MenuType, type MenuInput, type MenuTreeNode } from '@/types/menu'
import type { ApiId, PermissionRouteItem } from '@/types/api'
import {
  extractRoutePrefix, findUnmountedRoutes, groupRoutesByPrefix,
  suggestButtonTitleKey, suggestParentIdForPrefix,
} from './menuSeedTools'

interface ImportRow {
  code: string
  method: string
  path: string
  prefix: string
  title: string
  sort: number
  checked: boolean
}

export interface UnmountedRoutesImportModalProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  tree: MenuTreeNode[]
  routes: PermissionRouteItem[]
  onImported: () => void
}

const ALL_PREFIXES = '__ALL__'

export function UnmountedRoutesImportModal({
  open,
  onOpenChange,
  tree,
  routes,
  onImported,
}: UnmountedRoutesImportModalProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const has = useHasPerm()

  const [selectedPrefix, setSelectedPrefix] = useState<string>(ALL_PREFIXES)
  const [targetParentId, setTargetParentId] = useState<ApiId | null>(null)
  const [keyword, setKeyword] = useState('')
  const [rows, setRows] = useState<ImportRow[]>([])

  const unmountedRoutes = useMemo(() => findUnmountedRoutes(routes, tree), [routes, tree])
  const prefixGroups = useMemo(() => groupRoutesByPrefix(unmountedRoutes), [unmountedRoutes])

  const prefixOptions = useMemo(
    () => [
      { label: `${t('menu.allPrefixes')} (${unmountedRoutes.length})`, value: ALL_PREFIXES },
      ...prefixGroups.map((g) => ({ label: `${g.prefix} (${g.routes.length})`, value: g.prefix })),
    ],
    [prefixGroups, unmountedRoutes.length, t],
  )

  const parentOptions = useMemo(() => {
    const opts: { label: string; value: ApiId }[] = []
    const walk = (nodes: MenuTreeNode[], ancestors: string[]) => {
      for (const n of nodes) {
        if (n.type === MenuType.Button) continue
        // 角色授权面板（grantMenu）仅收集挂载在页面节点（Menu）下的按钮权限，禁止目录作为导入目标
        if (n.type === MenuType.Menu) {
          const label = ancestors.length ? `${ancestors.join(' / ')} / ${n.title}` : n.title
          opts.push({ label, value: n.id })
        }
        if (n.children.length) walk(n.children, [...ancestors, n.title])
      }
    }
    walk(tree, [])
    return opts
  }, [tree])

  const maxSortByParent = useMemo(() => {
    const map = new Map<string, number>()
    const walk = (nodes: MenuTreeNode[]) => {
      for (const n of nodes) {
        const maxChildSort = n.children
          .filter((c) => c.type === MenuType.Button)
          .reduce((acc, c) => Math.max(acc, c.sort), 0)
        map.set(String(n.id), maxChildSort)
        if (n.children.length) walk(n.children)
      }
    }
    walk(tree)
    return map
  }, [tree])

  const prevOpenRef = useRef(false)
  useEffect(() => {
    const wasOpen = prevOpenRef.current
    prevOpenRef.current = open
    if (!open || wasOpen) return
    const firstPrefix = prefixGroups[0]?.prefix ?? ALL_PREFIXES
    const suggested = firstPrefix !== ALL_PREFIXES ? suggestParentIdForPrefix(tree, firstPrefix) : null
    const baseSort = suggested != null ? (maxSortByParent.get(String(suggested)) ?? 0) : 0

    setKeyword('')
    setSelectedPrefix(firstPrefix)
    setTargetParentId(suggested)
    setRows(
      unmountedRoutes.map((r, i) => {
        const prefix = extractRoutePrefix(r.path)
        const key = suggestButtonTitleKey(r)
        return {
          code: r.code,
          method: r.method,
          path: r.path,
          prefix,
          title: key ? t(key) : r.method,
          sort: baseSort + i + 1,
          checked: firstPrefix !== ALL_PREFIXES && prefix === firstPrefix,
        }
      }),
    )
  }, [open, prefixGroups, tree, maxSortByParent, unmountedRoutes, t])

  const handlePrefixChange = (nextPrefix: string) => {
    setSelectedPrefix(nextPrefix)
    if (nextPrefix === ALL_PREFIXES) return
    const suggested = suggestParentIdForPrefix(tree, nextPrefix)
    setTargetParentId(suggested)
    const base = suggested != null ? (maxSortByParent.get(String(suggested)) ?? 0) : 0
    let offset = 1
    setRows((prev) =>
      prev.map((r) => {
        const matched = r.prefix === nextPrefix
        // 切换前缀时清空跨前缀隐藏项的勾选，避免保存时把前一组路由错挂到新目标页面下
        return matched ? { ...r, checked: true, sort: base + offset++ } : { ...r, checked: false }
      }),
    )
  }

  const handleParentChange = (pid: ApiId | null) => {
    setTargetParentId(pid)
    if (pid == null) return
    const base = maxSortByParent.get(String(pid)) ?? 0
    let offset = 1
    setRows((prev) =>
      prev.map((r) =>
        selectedPrefix === ALL_PREFIXES || r.prefix === selectedPrefix ? { ...r, sort: base + offset++ } : r,
      ),
    )
  }

  const visibleRows = useMemo(() => {
    const kw = keyword.trim().toLowerCase()
    return rows.filter((r) => {
      if (selectedPrefix !== ALL_PREFIXES && r.prefix !== selectedPrefix) return false
      if (!kw) return true
      return r.method.toLowerCase().includes(kw) || r.path.toLowerCase().includes(kw) || r.title.toLowerCase().includes(kw)
    })
  }, [rows, selectedPrefix, keyword])

  const checkedRows = useMemo(() => rows.filter((r) => r.checked), [rows])

  const patchRow = (code: string, patch: Partial<ImportRow>) =>
    setRows((prev) => prev.map((r) => (r.code === code ? { ...r, ...patch } : r)))

  const selectVisible = () => {
    const visibleCodes = new Set(visibleRows.map((r) => r.code))
    setRows((prev) => prev.map((r) => (visibleCodes.has(r.code) ? { ...r, checked: true } : r)))
  }

  const clearSelection = () => setRows((prev) => prev.map((r) => ({ ...r, checked: false })))

  const methodTagColor = (method: string) => {
    const m = method.toUpperCase()
    if (m === 'GET') return 'blue'
    if (m === 'POST') return 'green'
    if (m === 'PUT' || m === 'PATCH') return 'gold'
    if (m === 'DELETE') return 'red'
    return 'default'
  }

  const handleSubmit = async () => {
    if (targetParentId == null) {
      message.warning(t('menu.targetParentRequired'))
      return false
    }
    if (!checkedRows.length) return false

    const payload: MenuInput[] = checkedRows.map((r) => ({
      parentId: targetParentId,
      type: MenuType.Button,
      title: r.title.trim() || r.method,
      permission: r.code,
      sort: typeof r.sort === 'number' && Number.isFinite(r.sort) ? Math.max(0, Math.trunc(r.sort)) : 0,
      enabled: true,
      moduleId: null,
      path: '',
      component: '',
      icon: '',
      visible: true,
    }))

    if (has('POST:/api/v1/sys/menu/batch-add')) {
      try {
        await menuApi.batchAdd(payload)
        message.success(t('menu.importSuccess', { n: payload.length }))
        onImported()
      } catch (e) {
        message.error(translateError(e))
        return false
      }
      return
    }

    const savedCodes: string[] = []
    try {
      for (const item of payload) {
        await menuApi.add(item)
        savedCodes.push(item.permission)
      }
      message.success(t('menu.importSuccess', { n: payload.length }))
      onImported()
    } catch (e) {
      // 逐条回退途中失败：把已成功的从待导入列表剔除并刷新父树，防止重试时重复创建
      if (savedCodes.length) {
        setRows((prev) => prev.filter((r) => !savedCodes.includes(r.code)))
        onImported()
      }
      message.error(translateError(e))
      return false
    }
  }

  return (
    <FormContainer
      open={open}
      onOpenChange={onOpenChange}
      title={t('menu.importUnmountedTitle')}
      width={820}
      confirmText={t('common.save')}
      onConfirm={handleSubmit}
    >
      <Space vertical size={12} style={{ width: '100%' }}>
        <Alert type="info" showIcon title={t('menu.importUnmountedHint')} />
        {!rows.length ? (
          <Empty description={t('menu.noUnmountedRoutes')} style={{ padding: '24px 0' }} />
        ) : (
          <>
            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', gap: 8 }}>
              <Select
                value={selectedPrefix}
                onChange={handlePrefixChange}
                options={prefixOptions}
                showSearch={{ optionFilterProp: 'label' }}
                placeholder={t('menu.routePrefix')}
              />
              <Select
                value={targetParentId ?? undefined}
                onChange={(v) => handleParentChange((v as ApiId | undefined) ?? null)}
                options={parentOptions}
                allowClear
                showSearch={{ optionFilterProp: 'label' }}
                placeholder={t('menu.targetParent')}
              />
              <Input
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                allowClear
                placeholder={t('menu.batchSearchPlaceholder')}
                prefix={<AppIcon icon="ph:magnifying-glass" size={16} />}
              />
            </div>

            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
              <Space size={8}>
                <Button size="small" onClick={selectVisible}>{t('menu.selectVisible')}</Button>
                <Button size="small" type="text" onClick={clearSelection}>{t('menu.clearSelection')}</Button>
              </Space>
              <span style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary, #666)' }}>
                {t('menu.selectedCount', { n: checkedRows.length })}
              </span>
            </div>

            {!visibleRows.length ? (
              <Empty description={t('menu.noUnmountedRoutes')} style={{ padding: '24px 0' }} />
            ) : (
              <div style={{ maxHeight: '50vh', overflow: 'auto', display: 'flex', flexDirection: 'column', gap: 8 }}>
                {visibleRows.map((r) => (
                  <div key={r.code} style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                    <Checkbox checked={r.checked} onChange={(e) => patchRow(r.code, { checked: e.target.checked })} />
                    <Tag variant="filled" color={methodTagColor(r.method)} style={{ width: 68, textAlign: 'center', margin: 0 }}>
                      {r.method}
                    </Tag>
                    <span
                      title={r.code}
                      style={{
                        flex: 1,
                        minWidth: 0,
                        overflow: 'hidden',
                        textOverflow: 'ellipsis',
                        whiteSpace: 'nowrap',
                        fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace',
                        fontSize: 'var(--font-size-xs)',
                      }}
                    >
                      {r.path}
                    </span>
                    <Input
                      size="small"
                      value={r.title}
                      disabled={!r.checked}
                      placeholder={t('menu.buttonTitle')}
                      onChange={(e) => patchRow(r.code, { title: e.target.value })}
                      style={{ width: 150 }}
                    />
                    <InputNumber
                      size="small"
                      precision={0}
                      min={0}
                      value={r.sort}
                      disabled={!r.checked}
                      onChange={(v) => patchRow(r.code, { sort: typeof v === 'number' && Number.isFinite(v) ? Math.max(0, Math.trunc(v)) : 0 })}
                      style={{ width: 96 }}
                    />
                  </div>
                ))}
              </div>
            )}
          </>
        )}
      </Space>
    </FormContainer>
  )
}

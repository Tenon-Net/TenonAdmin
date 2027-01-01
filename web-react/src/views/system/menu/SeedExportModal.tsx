import { useCallback, useEffect, useMemo, useState } from 'react'
import { Alert, App, Button, Empty, Input, InputNumber, Select, Space, Switch, Tag } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import { FormContainer } from '@/components/FormContainer'
import type { ApiId, ModuleRow } from '@/types/api'
import type { MenuTreeNode } from '@/types/menu'
import {
  CONSUMER_SEED_MIN,
  computeSnowflakeFloor,
  generateMenuSeedCode,
  type MenuSeedIdStrategy,
} from './menuSeedTools'

type ExportScope = 'currentApp' | 'all' | 'subtree'

export interface SeedExportModalProps {
  open: boolean
  onClose: () => void
  tree: MenuTreeNode[]
  modules: ModuleRow[]
  moduleFilter: ApiId
  allModulesSentinel: ApiId
  unassignedSentinel: ApiId
  rootNode?: { id: ApiId; title: string } | null
}

export function SeedExportModal({
  open,
  onClose,
  tree,
  modules,
  moduleFilter,
  allModulesSentinel,
  unassignedSentinel,
  rootNode,
}: SeedExportModalProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()

  const [scope, setScope] = useState<ExportScope>('currentApp')
  const [idStrategy, setIdStrategy] = useState<MenuSeedIdStrategy>('preserve')
  const [excludeBuiltIn, setExcludeBuiltIn] = useState(true)
  const [startId, setStartId] = useState<number>(CONSUMER_SEED_MIN)
  const maxStartId = useMemo(() => {
    const maxBig = computeSnowflakeFloor() - 1n
    return maxBig > BigInt(Number.MAX_SAFE_INTEGER) ? Number.MAX_SAFE_INTEGER : Number(maxBig)
  }, [])
  const [namespaceName, setNamespaceName] = useState('MyApp.Seed')
  const [className, setClassName] = useState('AppMenuSeed')

  const idStrategyOptions = useMemo(
    () => [
      { label: t('menu.seedIdPreserve'), value: 'preserve' as MenuSeedIdStrategy },
      { label: t('menu.seedIdRenumber'), value: 'renumber' as MenuSeedIdStrategy },
    ],
    [t],
  )

  useEffect(() => {
    if (open) {
      setScope(rootNode ? 'subtree' : 'currentApp')
    }
  }, [open, rootNode])

  const scopeOptions = useMemo(() => {
    const currentAppName = moduleFilter === allModulesSentinel
      ? t('menu.moduleAll')
      : moduleFilter === unassignedSentinel
        ? t('menu.moduleUnassigned')
        : modules.find((m) => String(m.id) === String(moduleFilter))?.title ?? t('menu.seedScopeCurrentApp')

    const opts: { label: string; value: ExportScope }[] = [
      { label: `${t('menu.seedScopeCurrentApp')} (${currentAppName})`, value: 'currentApp' },
      { label: t('menu.seedScopeAll'), value: 'all' },
    ]
    if (rootNode) {
      opts.unshift({ label: `${t('menu.seedScopeSubtree')} (${rootNode.title})`, value: 'subtree' })
    }
    return opts
  }, [moduleFilter, allModulesSentinel, unassignedSentinel, modules, rootNode, t])

  const seedResult = useMemo(
    () =>
      generateMenuSeedCode(tree, {
        namespaceName,
        className,
        startId,
        excludeBuiltIn,
        idStrategy,
        rootId: scope === 'subtree' ? rootNode?.id ?? null : null,
        moduleFilter: scope === 'currentApp' ? moduleFilter : allModulesSentinel,
        allModulesSentinel,
        unassignedSentinel,
      }),
    [tree, namespaceName, className, startId, excludeBuiltIn, idStrategy, scope, rootNode, moduleFilter, allModulesSentinel, unassignedSentinel],
  )

  const copyCode = async () => {
    if (!seedResult.code) return
    try {
      await navigator.clipboard.writeText(seedResult.code)
      message.success(t('menu.copied'))
    } catch {
      const el = document.createElement('textarea')
      el.value = seedResult.code
      el.style.position = 'fixed'
      el.style.opacity = '0'
      document.body.appendChild(el)
      el.select()
      document.execCommand('copy')
      document.body.removeChild(el)
      message.success(t('menu.copied'))
    }
  }

  const downloadCs = () => {
    if (!seedResult.code) return
    const safeName = (className || 'AppMenuSeed').replace(/[^A-Za-z0-9_]/g, '') || 'AppMenuSeed'
    const blob = new Blob([seedResult.code], { type: 'text/plain;charset=utf-8' })
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = `${safeName}.cs`
    document.body.appendChild(link)
    link.click()
    document.body.removeChild(link)
    URL.revokeObjectURL(url)
  }

  const handleOpenChange = useCallback(
    (next: boolean) => {
      if (!next) onClose()
    },
    [onClose],
  )

  return (
    <FormContainer
      open={open}
      onOpenChange={handleOpenChange}
      title={t('menu.exportSeedTitle')}
      width={860}
      confirmText={t('common.close')}
      hideCancel
    >
      <Space vertical size={12} style={{ width: '100%' }}>
        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(3, minmax(0, 1fr))', gap: 10 }}>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
            <span style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary, #666)' }}>{t('menu.seedScope')}</span>
            <Select value={scope} onChange={setScope} options={scopeOptions} />
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
            <span style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary, #666)' }}>{t('menu.seedIdStrategy')}</span>
            <Select value={idStrategy} onChange={setIdStrategy} options={idStrategyOptions} />
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
            <span style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary, #666)' }}>{t('menu.seedNamespace')}</span>
            <Input value={namespaceName} onChange={(e) => setNamespaceName(e.target.value)} placeholder="MyApp.Seed" />
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
            <span style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary, #666)' }}>{t('menu.seedClassName')}</span>
            <Input value={className} onChange={(e) => setClassName(e.target.value)} placeholder="AppMenuSeed" />
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
            <span title={t('menu.seedStartIdHint')} style={{ fontSize: 'var(--font-size-xs)', color: 'var(--color-text-secondary, #666)' }}>
              {t('menu.seedStartId')}
            </span>
            <InputNumber
              precision={0}
              min={CONSUMER_SEED_MIN}
              max={maxStartId}
              value={startId}
              onChange={(v) => setStartId(typeof v === 'number' && Number.isFinite(v) ? Math.trunc(v) : CONSUMER_SEED_MIN)}
              style={{ width: '100%' }}
            />
          </div>
        </div>

        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
          <Space align="center" size={8}>
            <Switch checked={excludeBuiltIn} onChange={setExcludeBuiltIn} />
            <span style={{ fontSize: 'var(--font-size-sm)' }}>{t('menu.seedExcludeBuiltIn')}</span>
            <Tag variant="filled" color="blue">
              {t('menu.seedSummary', { count: seedResult.itemCount, skipped: seedResult.skippedBuiltInCount })}
            </Tag>
          </Space>
          <Space size={8}>
            <Button
              size="small"
              icon={<AppIcon icon="ph:download-simple" size={15} />}
              disabled={!seedResult.itemCount}
              onClick={downloadCs}
            >
              {t('menu.downloadCs')}
            </Button>
            <Button
              type="primary"
              size="small"
              icon={<AppIcon icon="ph:copy" size={15} />}
              disabled={!seedResult.itemCount}
              onClick={() => void copyCode()}
            >
              {t('menu.copyCode')}
            </Button>
          </Space>
        </div>

        {seedResult.overflowError ? (
          <Alert type="error" showIcon title={t('menu.seedOverflow')} />
        ) : !seedResult.itemCount ? (
          <Empty description={t('menu.seedEmpty')} style={{ padding: '24px 0' }} />
        ) : (
          <pre
            style={{
              margin: 0,
              padding: '12px 14px',
              maxHeight: '48vh',
              overflow: 'auto',
              borderRadius: 6,
              border: '1px solid var(--color-border)',
              background: 'var(--color-fill)',
              color: 'var(--color-text-primary)',
              fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace',
              fontSize: 'var(--font-size-xs)',
              lineHeight: 1.55,
              whiteSpace: 'pre',
            }}
          >
            <code>{seedResult.code}</code>
          </pre>
        )}
      </Space>
    </FormContainer>
  )
}

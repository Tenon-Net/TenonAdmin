import { useEffect, useRef, useState } from 'react'
import { Alert, App, Button, Card, Checkbox, Flex, Form, Input, Spin, Table, Tag, Typography, type TableColumnsType } from 'antd'
import { useTranslation } from 'react-i18next'
import { mcpApi, mcpPermissions } from '@/api/mcp'
import type { McpDashboard, McpGrant, McpGrantInput, McpIssuedGrant } from '@/types/mcp'
import { CopyText } from '@/components/CopyText'
import { useConfirm } from '@/hooks/useConfirm'
import { useHasPerm } from '@/stores/auth'
import { translateError } from '@/utils/error'

function isRevocable(grant: McpGrant) {
  return grant.revocable ?? grant.active
}

function GrantTable({ grants, onRevoke }: { grants: McpGrant[]; onRevoke?: (grant: McpGrant) => void }) {
  const { t, i18n } = useTranslation()
  const dateFormat = new Intl.DateTimeFormat(i18n.language, { dateStyle: 'short', timeStyle: 'short' })
  function formatDate(value: string | null) {
    if (!value) return '—'
    const timestamp = Date.parse(value)
    return Number.isNaN(timestamp) ? value : dateFormat.format(timestamp)
  }
  const columns: TableColumnsType<McpGrant> = [
    {
      title: t('mcp.clientName'),
      dataIndex: 'clientName',
      render: (name: string, grant) => (
        <Flex vertical gap={4}>
          <Typography.Text>{name}</Typography.Text>
          <Flex wrap gap={4}>
            <Tag>{grant.kind === 'oauth' ? t('mcp.oauth') : t('mcp.personalToken')}</Tag>
            <Tag>{t(grant.sessionBound ? 'mcp.bound' : 'mcp.independent')}</Tag>
          </Flex>
        </Flex>
      ),
    },
    {
      title: t('mcp.tools'),
      dataIndex: 'tools',
      render: (tools: string[]) => <Flex wrap gap={4}>{tools.map((tool) => <Tag key={tool}>{tool}</Tag>)}</Flex>,
    },
    {
      title: t('common.status'),
      dataIndex: 'active',
      render: (active: boolean, grant) => (
        <Tag color={active ? 'success' : undefined}>
          {t(active ? 'mcp.active' : grant.revocable ? 'mcp.unavailable' : 'mcp.inactive')}
        </Tag>
      ),
    },
    { title: t('mcp.expiresAt'), dataIndex: 'expiresAt', render: formatDate, width: 166 },
    { title: t('mcp.lastUsedAt'), dataIndex: 'lastUsedAt', render: formatDate, width: 166 },
  ]
  if (onRevoke) {
    columns.push({
      title: t('common.operation'),
      key: 'actions',
      width: 96,
      render: (_, grant) => (
        <Button type="link" danger size="small" disabled={!isRevocable(grant)} onClick={() => onRevoke(grant)}>
          {t('mcp.revoke')}
        </Button>
      ),
    })
  }

  return <Table<McpGrant> rowKey="id" dataSource={grants} columns={columns} size="small" scroll={{ x: 800 }} />
}

function RevokeManagedGrants({ userId, canRevoke, canRevokeAll }: { userId: string; canRevoke: boolean; canRevokeAll: boolean }) {
  const { t } = useTranslation()
  const { confirm } = useConfirm()
  const [grants, setGrants] = useState<McpGrant[]>([])
  const [loadError, setLoadError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [revision, setRevision] = useState(0)

  function reload() {
    setLoading(true)
    setLoadError(null)
    setRevision((value) => value + 1)
  }

  useEffect(() => {
    let current = true
    mcpApi.userGrants(userId).then((rows) => {
      if (current) setGrants(rows)
    }).catch((error: unknown) => {
      if (current) setLoadError(translateError(error))
    }).finally(() => {
      if (current) setLoading(false)
    })
    return () => { current = false }
  }, [userId, revision])

  async function revoke(grant?: McpGrant) {
    const ok = await confirm({
      content: grant
        ? t('mcp.revokeManagedConfirm', { client: grant.clientName, userId })
        : t('mcp.revokeAllConfirm', { userId }),
      action: () => grant ? mcpApi.revokeUserGrant(userId, grant.id) : mcpApi.revokeAllUserGrants(userId),
      successMsg: t('mcp.revoked'),
    })
    if (ok) reload()
  }

  if (loading) return <Spin />
  if (loadError) return <Alert type="error" title={loadError} action={<Button onClick={reload}>{t('common.retry')}</Button>} />
  return (
    <Flex vertical gap={12}>
      <Flex justify="space-between" align="center" gap={8} wrap>
        <Typography.Text strong>{t('mcp.managingUser', { userId })}</Typography.Text>
        {canRevokeAll && (
          <Button danger disabled={!grants.some(isRevocable)} onClick={() => void revoke()}>
            {t('mcp.revokeAll')}
          </Button>
        )}
      </Flex>
      <GrantTable grants={grants} onRevoke={canRevoke ? (grant) => void revoke(grant) : undefined} />
    </Flex>
  )
}

function ManageUserGrants() {
  const { t } = useTranslation()
  const hasPerm = useHasPerm()
  const { confirm } = useConfirm()
  const [query, setQuery] = useState<{ userId: string; revision: number } | null>(null)
  const canList = hasPerm(mcpPermissions.list)
  const canRevokeAll = hasPerm(mcpPermissions.revokeAll)

  function submit({ userId }: { userId: string }) {
    if (canList) {
      setQuery((previous) => ({ userId, revision: (previous?.revision ?? 0) + 1 }))
    } else if (canRevokeAll) {
      void confirm({
        content: t('mcp.revokeAllConfirm', { userId }),
        action: () => mcpApi.revokeAllUserGrants(userId),
        successMsg: t('mcp.revoked'),
      })
    }
  }

  if (!canList && !canRevokeAll) return null
  return (
    <Card title={t('mcp.manageTitle')} size="small">
      <Flex vertical gap={12}>
        <Typography.Text type="secondary">{t('mcp.manageHint')}</Typography.Text>
        <Form<{ userId: string }> layout="inline" onFinish={submit}>
          <Form.Item name="userId" label={t('mcp.userId')} rules={[{
            validator: (_, value: string) => /^[1-9]\d{0,18}$/.test(value) && BigInt(value) <= 9223372036854775807n
              ? Promise.resolve() : Promise.reject(new Error(t('mcp.userIdInvalid'))),
          }]}>
            <Input inputMode="numeric" maxLength={19} />
          </Form.Item>
          <Button htmlType="submit" danger={!canList}>{t(canList ? 'common.search' : 'mcp.revokeAll')}</Button>
        </Form>
        {canList && query && (
          <RevokeManagedGrants
            key={query.revision}
            userId={query.userId}
            canRevoke={hasPerm(mcpPermissions.revoke)}
            canRevokeAll={canRevokeAll}
          />
        )}
      </Flex>
    </Card>
  )
}

function IssueGrant({ dashboard, onIssued }: { dashboard: McpDashboard; onIssued: (issued: McpIssuedGrant) => void }) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const [form] = Form.useForm<McpGrantInput>()
  const tools = Form.useWatch('tools', form) ?? []
  const [issuing, setIssuing] = useState(false)
  const current = useRef(false)
  const bound = dashboard.requireSession || dashboard.tools.some((tool) => tools.includes(tool.name) && tool.requiresSession)

  useEffect(() => {
    current.current = true
    return () => { current.current = false }
  }, [])

  async function issue(values: McpGrantInput) {
    setIssuing(true)
    try {
      const issued = await mcpApi.issue({ clientName: values.clientName.trim(), tools: values.tools })
      if (!current.current) return
      onIssued(issued)
    } catch (error) {
      if (current.current) message.error(translateError(error))
    } finally {
      if (current.current) setIssuing(false)
    }
  }

  if (dashboard.tools.length === 0) return <Alert type="info" title={t('mcp.noTools')} />

  return (
    <Form form={form} layout="vertical" onFinish={(values) => void issue(values)} disabled={issuing}>
      <Form.Item
        name="clientName"
        label={t('mcp.clientName')}
        rules={[{ required: true, whitespace: true, max: 80, message: t('mcp.clientNameRequired') }]}
      >
        <Input maxLength={80} placeholder={t('mcp.clientPlaceholder')} />
      </Form.Item>
      <Form.Item
        name="tools"
        label={t('mcp.tools')}
        rules={[{ required: true, type: 'array', min: 1, message: t('mcp.toolsRequired') }]}
      >
        <Checkbox.Group aria-label={t('mcp.tools')}>
          <Flex vertical gap={8}>
            {dashboard.tools.map((tool) => (
              <Checkbox key={tool.name} value={tool.name}>
                <Typography.Text code>{tool.name}</Typography.Text>
                {' '}{tool.description}
              </Checkbox>
            ))}
          </Flex>
        </Checkbox.Group>
      </Form.Item>
      <Flex vertical gap={12}>
        <Alert type="info" title={t(bound ? 'mcp.boundHint' : 'mcp.independentHint', { hours: bound ? dashboard.boundHours : dashboard.tokenHours })} />
        <div><Button type="primary" htmlType="submit" loading={issuing}>{t('mcp.issue')}</Button></div>
      </Flex>
    </Form>
  )
}

export default function McpAuthorization() {
  const { t } = useTranslation()
  const { confirm } = useConfirm()
  const [dashboard, setDashboard] = useState<McpDashboard | null>(null)
  const [issued, setIssued] = useState<McpIssuedGrant | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [revision, setRevision] = useState(0)

  useEffect(() => {
    let current = true
    mcpApi.dashboard().then((value) => {
      if (current) setDashboard(value)
    }).catch((error: unknown) => {
      if (current) setLoadError(translateError(error))
    })
    return () => { current = false }
  }, [revision])

  function retry() {
    setLoadError(null)
    setRevision((value) => value + 1)
  }

  async function revoke(grant: McpGrant) {
    const ok = await confirm({
      content: t('mcp.revokeConfirm', { client: grant.clientName }),
      action: () => mcpApi.revoke(grant.id),
      successMsg: t('mcp.revoked'),
    })
    if (ok) {
      setIssued((value) => value?.grant.id === grant.id ? null : value)
      updateGrants((grants) => grants.map((item) => item.id === grant.id ? { ...item, active: false, revocable: false } : item))
    }
  }

  function updateGrants(update: (grants: McpGrant[]) => McpGrant[]) {
    setDashboard((value) => value && { ...value, grants: update(value.grants) })
  }

  return (
    <Card id="mcp-authorization" title={t('mcp.title')} style={{ maxWidth: 1040 }}>
      {loadError ? (
        <Alert type="error" title={loadError} action={<Button onClick={retry}>{t('common.retry')}</Button>} />
      ) : dashboard ? (
        <Flex vertical gap={20}>
          <Flex vertical gap={4}>
            <Typography.Text strong>{t('mcp.resourceUrl')}</Typography.Text>
            <CopyText value={dashboard.resourceUrl} showMessage />
            {dashboard.oAuthEnabled && <Typography.Text type="secondary">{t('mcp.oauthHint')}</Typography.Text>}
          </Flex>
          {issued ? (
            <Alert
              type="warning"
              showIcon
              title={t('mcp.tokenTitle')}
              description={(
                <Flex vertical gap={8}>
                  <Typography.Text>{t('mcp.tokenHint')}</Typography.Text>
                  <CopyText value={issued.token} monospace truncate showMessage />
                  <Button onClick={() => setIssued(null)}>{t('mcp.tokenDone')}</Button>
                </Flex>
              )}
            />
          ) : (
            <IssueGrant dashboard={dashboard} onIssued={(value) => {
              setIssued(value)
              updateGrants((grants) => [value.grant, ...grants])
            }} />
          )}
          <Card title={t('mcp.personalGrants')} size="small">
            <GrantTable grants={dashboard.grants} onRevoke={(grant) => void revoke(grant)} />
          </Card>
          <ManageUserGrants />
        </Flex>
      ) : <Spin />}
    </Card>
  )
}

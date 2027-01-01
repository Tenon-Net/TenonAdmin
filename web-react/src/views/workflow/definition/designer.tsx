// 流程设计器。菜单 component 填 `workflow/definition/designer`;`?id=` 打开已有定义,无 id 先建草稿。
// 灰底可缩放画布 + 递归节点树 + 节点配置抽屉;保存前先过 validateModel,不把非法结构推给后端。
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { App, Button, Card, Drawer, Empty, Form, Input, Space, Spin, Tag, Typography } from 'antd'
import { useTranslation } from 'react-i18next'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { AppIcon } from '@/components/AppIcon'
import { DetailPage } from '@/components/DetailPage'
import { IconPicker } from '@/components/IconPicker'
import { useConfirm } from '@/hooks/useConfirm'
import { useHasPerm } from '@/stores/auth'
import { ApiError, wfDefinitionApi } from '@/api'
import { translateError } from '@/utils/error'
import { withDesignerNodeName } from '@/workflow/designerError'
import { rememberParticipantNames } from '@/workflow/participantNames'
import { cloneModel, createDefaultModel, findNode, validateModel, type WfModelIssue } from '@/workflow/model'
import { normalizeWfId, type WfId } from '@/workflow/id'
import { DEF_STATUS, formatDateTime } from '@/workflow/statusLabels'
import type { WfDefinitionInput, WfDefinitionVersion } from '@/types/workflow'
import type { WfModel, WfNode } from '@/workflow/schema'
import { WfConfigDrawer } from './components/WfConfigDrawer'
import { WfNodeTree } from './components/WfNodeTree'
import './components/wf-designer.css'
import '../wf-identity.css'

const ZOOM_MIN = 50
const ZOOM_MAX = 200
const ZOOM_STEP = 10

interface DesignerFormValues {
  name?: string
  groupName?: string
}

function serializeDraftState(name: string, groupName: string, icon: string | null, model: WfModel): string {
  return JSON.stringify({
    name: name.trim(),
    groupName: groupName.trim() || null,
    icon: icon?.trim() || null,
    model,
  })
}

function hasNestedChildren(node: WfNode): boolean {
  if (node.type === 'branch') return (node.conditions ?? []).some((arm) => Boolean(arm.next))
  if (node.type === 'parallel') return (node.parallelArms ?? []).some((arm) => Boolean(arm.next))
  return false
}

/** 定义状态 tag(与列表页同一套色)。 */
const STATUS_TAG: Record<number, { color: string; key: string }> = {
  [DEF_STATUS.DRAFT]: { color: 'default', key: 'workflow.definition.status.draft' },
  [DEF_STATUS.PUBLISHED]: { color: 'success', key: 'workflow.definition.status.published' },
  [DEF_STATUS.DISABLED]: { color: 'warning', key: 'workflow.definition.status.disabled' },
}

function clampZoom(value: number): number {
  const snapped = Math.round(value / ZOOM_STEP) * ZOOM_STEP
  return Math.min(ZOOM_MAX, Math.max(ZOOM_MIN, snapped))
}

export default function WfDesignerPage() {
  const { t, i18n } = useTranslation()
  const { message } = App.useApp()
  const { ask } = useConfirm()
  const [serverNodeErrors, setServerNodeErrors] = useState<Record<string, string>>({})
  const has = useHasPerm()
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()

  const [form] = Form.useForm<DesignerFormValues>()
  const [loading, setLoading] = useState(false)
  const [saving, setSaving] = useState(false)
  const [defId, setDefId] = useState<WfId | null>(null)
  const [status, setStatus] = useState<number | null>(null)
  const [model, setModel] = useState<WfModel>(createDefaultModel())
  const [cleanSnapshot, setCleanSnapshot] = useState('')
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [drawerOpen, setDrawerOpen] = useState(false)
  const [newName, setNewName] = useState('')
  const [icon, setIcon] = useState<string | null>(null)
  const [versionsOpen, setVersionsOpen] = useState(false)
  const [versionsLoading, setVersionsLoading] = useState(false)
  const [versions, setVersions] = useState<WfDefinitionVersion[]>([])

  const watchedName = Form.useWatch('name', form) ?? ''
  const watchedGroup = Form.useWatch('groupName', form) ?? ''
  const isDirty = defId !== null
    && cleanSnapshot !== ''
    && serializeDraftState(watchedName, watchedGroup, icon, model) !== cleanSnapshot

  useEffect(() => {
    if (!isDirty) return
    const handler = (event: BeforeUnloadEvent) => {
      event.preventDefault()
      event.returnValue = ''
    }
    window.addEventListener('beforeunload', handler)
    return () => window.removeEventListener('beforeunload', handler)
  }, [isDirty])

  const [zoom, setZoom] = useState(100)
  const canvasRef = useRef<HTMLDivElement>(null)
  const stageRef = useRef<HTMLDivElement>(null)
  const loadSeqRef = useRef(0)

  const queryId = useMemo(() => normalizeWfId(searchParams.get('id')), [searchParams])

  const issueText = (issue: WfModelIssue) => {
    const key = `workflow.designer.issue.${issue.code}`
    const message = i18n.exists(key) ? t(key) : t('workflow.designer.invalid')
    if (!issue.nodeId) return message
    const nodeName = findNode(model.root, issue.nodeId)?.name?.trim() || issue.nodeId
    return t('workflow.designer.issue.onNode', { nodeId: nodeName, message })
  }

  const errorMessages = useMemo(() => {
    const map: Record<string, string> = {}
    for (const issue of validateModel(model)) {
      if (!issue.nodeId || map[issue.nodeId]) continue
      const key = `workflow.designer.issue.${issue.code}`
      map[issue.nodeId] = i18n.exists(key) ? t(key) : t('workflow.designer.invalid')
    }
    return { ...map, ...serverNodeErrors }
  }, [i18n, model, serverNodeErrors, t])

  const errorIds = useMemo(() => new Set(Object.keys(errorMessages)), [errorMessages])

  useEffect(() => { setServerNodeErrors({}) }, [model])

  const load = useCallback(
    async (id: WfId) => {
      const seq = ++loadSeqRef.current
      setLoading(true)
      try {
        const detail = await wfDefinitionApi.get(id)
        if (seq !== loadSeqRef.current) return
        setDefId(normalizeWfId(detail.id))
        setStatus(detail.status == null ? null : Number(detail.status))
        rememberParticipantNames(detail.participantNames)
        const nextModel = cloneModel((detail.model as WfModel | undefined) ?? createDefaultModel())
        const nextName = detail.name ?? ''
        const nextGroup = detail.groupName ?? ''
        const nextIcon = detail.icon ?? null
        setModel(nextModel)
        form.setFieldsValue({ name: nextName, groupName: nextGroup })
        setIcon(nextIcon)
        setCleanSnapshot(serializeDraftState(nextName, nextGroup, nextIcon, nextModel))
      } catch (e) {
        if (seq === loadSeqRef.current) message.error(translateError(e))
      } finally {
        if (seq === loadSeqRef.current) setLoading(false)
      }
    },
    [form, message],
  )

  useEffect(() => {
    // 详情页按 pathname 缓存，query 变化时必须先清掉上一份定义，避免“新建”误改旧草稿。
    loadSeqRef.current += 1
    setLoading(false)
    setDefId(null)
    setStatus(null)
    setModel(createDefaultModel())
    setCleanSnapshot('')
    setSelectedId(null)
    setDrawerOpen(false)
    setVersionsOpen(false)
    setNewName('')
    setIcon(null)
    setZoom(100)
    form.resetFields()
    if (queryId) void load(queryId)
  }, [queryId, load, form])

  /** 适配画布:按未缩放尺寸算比例,只缩不放(超出可视区才动)。 */
  const fitZoom = () => {
    const canvas = canvasRef.current
    const stage = stageRef.current
    if (!canvas || !stage) return
    const pad = 72
    const availW = Math.max(1, canvas.clientWidth - pad)
    const availH = Math.max(1, canvas.clientHeight - pad)
    const scaleNow = zoom / 100
    const w = Math.max(1, stage.offsetWidth / scaleNow)
    const h = Math.max(1, stage.offsetHeight / scaleNow)
    setZoom(clampZoom(Math.min(1, availW / w, availH / h) * 100))
  }

  const handleModelChange = (next: WfModel) => {
    setModel(next)
    if (selectedId && !findNode(next.root, selectedId)) {
      setSelectedId(null)
      setDrawerOpen(false)
    }
  }

  const confirmRemoveNode = async (node: WfNode): Promise<boolean> => {
    if (!hasNestedChildren(node)) return true
    const label = node.name?.trim() || t(`workflow.node.${node.type}`)
    return ask({ content: t('workflow.designer.deleteNodeConfirm', { name: label }) })
  }

  const confirmRemoveArm = async (owner: WfNode, armId: string): Promise<boolean> => {
    const arms = owner.type === 'branch' ? owner.conditions : owner.type === 'parallel' ? owner.parallelArms : undefined
    const arm = arms?.find((item) => item.id === armId)
    if (!arm?.next) return true
    const label = arm.name?.trim() || t('workflow.designer.armName')
    return ask({ content: t('workflow.designer.deleteNodeConfirm', { name: label }) })
  }

  const openVersions = async () => {
    if (!defId) return
    setVersionsOpen(true)
    setVersionsLoading(true)
    try {
      setVersions(await wfDefinitionApi.versions(defId))
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setVersionsLoading(false)
    }
  }

  const onSelect = (node: WfNode) => {
    setSelectedId(node.id)
    setDrawerOpen(true)
  }

  /** 保存草稿。返回是否成功(发布前先存一次)。结构非法时不提交。quiet 时不弹成功提示,避免和发布提示叠在一起。 */
  const save = async (options?: { quiet?: boolean }): Promise<boolean> => {
    if (!defId) return false
    const v = await form.validateFields().catch(() => null)
    if (!v) return false
    const issues = validateModel(model)
    if (issues.length) {
      message.warning(issues.map(issueText).join('；'))
      return false
    }
    setSaving(true)
    try {
      const nextName = v.name?.trim() || t('workflow.designer.untitled')
      const nextGroup = v.groupName?.trim() || ''
      await wfDefinitionApi.update({
        id: defId,
        name: nextName,
        groupName: nextGroup || null,
        icon,
        model: model as WfDefinitionInput['model'],
      })
      setCleanSnapshot(serializeDraftState(nextName, nextGroup, icon, model))
      if (!options?.quiet) message.success(t('common.success'))
      return true
    } catch (e) {
      message.error(translateError(withDesignerNodeName(e, model.root)))
      return false
    } finally {
      setSaving(false)
    }
  }

  const publish = async () => {
    if (!defId) return
    setServerNodeErrors({})
    if (!(await save({ quiet: true }))) return
    try {
      await wfDefinitionApi.publish(defId)
      message.success(t('workflow.designer.published'))
      await load(defId)
    } catch (e) {
      const named = withDesignerNodeName(e, model.root)
      const nodeId = e instanceof ApiError ? String(e.args?.nodeId ?? '') : ''
      if (nodeId) setServerNodeErrors({ [nodeId]: translateError(named) })
      // 内容没变不会生成新版本,这是提示而不是失败。
      const notice = e instanceof ApiError && e.code === 48052 ? message.warning : message.error
      notice(translateError(named))
    }
  }

  /** 空态建草稿:add 拿到 id 后就地打开(带 `?id=`),不跳回列表再点一次「设计」。 */
  const createDraft = async () => {
    const name = newName.trim()
    if (!name) {
      message.warning(t('workflow.designer.nameRequired'))
      return
    }
    setSaving(true)
    try {
      const id = await wfDefinitionApi.add({ name, model: createDefaultModel() as WfDefinitionInput['model'] })
      navigate(`/workflow/definition/designer?id=${id}`, { replace: true })
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setSaving(false)
    }
  }

  const statusTag = status == null ? null : STATUS_TAG[status]

  const handleBack = async () => {
    if (isDirty && !(await ask({ content: t('workflow.designer.unsavedLeaveConfirm') }))) return
    navigate('/workflow/definition')
  }

  return (
    <DetailPage
      title={t('workflow.designer.title')}
      loading={loading}
      onBack={() => void handleBack()}
      actions={
        defId ? (
          <div className="wf-toolbar">
            <Space size={8} wrap>
              <Form form={form} layout="inline">
                <Form.Item
                  name="name"
                  rules={[{ required: true, whitespace: true, message: t('workflow.designer.nameRequired') }]}
                >
                  <Input className="wf-name" placeholder={t('workflow.designer.name')} />
                </Form.Item>
                <Form.Item name="groupName">
                  <Input placeholder={t('workflow.designer.groupPlaceholder')} style={{ width: 160 }} allowClear />
                </Form.Item>
              </Form>
              <div style={{ width: 170 }}>
                <IconPicker
                  value={icon ?? ''}
                  placeholder={t('workflow.designer.icon')}
                  onChange={(v) => setIcon(v || null)}
                />
              </div>
            </Space>
            <Space size={8}>
              {statusTag ? <Tag color={statusTag.color}>{t(statusTag.key)}</Tag> : null}
              <Button
                type="text"
                icon={<AppIcon icon="ph:clock-counter-clockwise" size={16} />}
                onClick={() => void openVersions()}
              >
                {t('workflow.designer.versions')}
              </Button>
              {has('POST:/api/v1/workflow/definition/update') && (
                <Button icon={<AppIcon icon="ph:floppy-disk" size={16} />} loading={saving} onClick={() => void save()}>
                  {t('common.save')}
                </Button>
              )}
              {has('POST:/api/v1/workflow/definition/update')
                && has('POST:/api/v1/workflow/definition/publish') && (
                <Button type="primary" icon={<AppIcon icon="ph:paper-plane-tilt" size={16} />} loading={saving} onClick={() => void publish()}>
                  {t('workflow.designer.publish')}
                </Button>
              )}
            </Space>
          </div>
        ) : null
      }
    >
      {defId === null && !loading ? (
        <Card size="small">
          <Empty description={t('workflow.designer.needId')}>
            {has('POST:/api/v1/workflow/definition/add') ? (
              <Space size={8}>
                <Input
                  value={newName}
                  onChange={(e) => setNewName(e.target.value)}
                  onPressEnter={() => void createDraft()}
                  placeholder={t('workflow.designer.name')}
                  style={{ width: 260 }}
                />
                <Button type="primary" loading={saving} onClick={() => void createDraft()}>
                  {t('workflow.designer.create')}
                </Button>
              </Space>
            ) : null}
          </Empty>
        </Card>
      ) : (
        <div className="wf-canvas-wrap">
          <div ref={canvasRef} className="wf-canvas">
            <div className="wf-stage">
              {/* CSS `zoom` 而不是 transform:布局跟着缩放走,画布滚动区尺寸才对得上(与 Vue 侧同一手法)。 */}
              <div ref={stageRef} className="wf-stage-inner" style={{ zoom: zoom / 100 }}>
                <WfNodeTree
                  model={model}
                  selectedId={selectedId}
                  errorIds={errorIds}
                  errorMessages={errorMessages}
                  confirmRemoveNode={confirmRemoveNode}
                  confirmRemoveArm={confirmRemoveArm}
                  onModelChange={handleModelChange}
                  onSelect={onSelect}
                />
              </div>
            </div>
          </div>

          <div className="wf-zoom" role="toolbar" aria-label={t('workflow.designer.zoom')}>
            <button
              type="button" className="wf-zoom-btn" disabled={zoom <= ZOOM_MIN}
              aria-label={t('workflow.designer.zoomOut')} onClick={() => setZoom(clampZoom(zoom - ZOOM_STEP))}
            >
              <AppIcon icon="ph:minus" size={14} />
            </button>
            <span className="wf-zoom-pct">{zoom}%</span>
            <button
              type="button" className="wf-zoom-btn" disabled={zoom >= ZOOM_MAX}
              aria-label={t('workflow.designer.zoomIn')} onClick={() => setZoom(clampZoom(zoom + ZOOM_STEP))}
            >
              <AppIcon icon="ph:plus" size={14} />
            </button>
            <button
              type="button" className="wf-zoom-btn wf-zoom-fit"
              aria-label={t('workflow.designer.zoomFit')} onClick={fitZoom}
            >
              <AppIcon icon="ph:corners-out" size={14} />
            </button>
          </div>
        </div>
      )}

      <WfConfigDrawer
        open={drawerOpen}
        model={model}
        nodeId={selectedId}
        onOpenChange={setDrawerOpen}
        onModelChange={handleModelChange}
      />

      <Drawer
        open={versionsOpen}
        title={t('workflow.designer.versionHistory')}
        width={360}
        onClose={() => setVersionsOpen(false)}
      >
        <Spin spinning={versionsLoading}>
          {versions.length > 0 ? (
            <Space orientation="vertical" size={8} style={{ width: '100%' }}>
              {versions.map((ver) => (
                <div
                  key={String(ver.id ?? ver.version)}
                  style={{
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'space-between',
                    padding: '8px 12px',
                    border: '1px solid var(--color-border)',
                    borderRadius: 6,
                  }}
                >
                  <Tag color="processing">v{ver.version}</Tag>
                  <Typography.Text type="secondary" style={{ fontSize: 'var(--font-size-xs)' }}>
                    {t('workflow.designer.publishedAt')}：{formatDateTime(ver.publishTime)}
                  </Typography.Text>
                </div>
              ))}
            </Space>
          ) : (
            <Empty description={t('workflow.designer.versionEmpty')} />
          )}
        </Spin>
      </Drawer>
    </DetailPage>
  )
}

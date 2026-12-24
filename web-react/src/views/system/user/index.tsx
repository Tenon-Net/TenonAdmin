// 用户管理页。C1 起改用共享组件层:写侧表单走 <FormContainer>(Modal/Drawer 二合一,onConfirm owns
// loading+close),行内启停走 <StatusSwitch>(悲观 + 自动回滚),性别下拉/列翻译走 <DictSelect>/<DictTag>。
// 表单两列栅格 + 机构/职位/主管控件对齐 Vue 用户页;仅头像仍是 Form 外受控 state(save 时并回)。
// 导入导出(G7):ImportWizard 四步向导 + ExportColumnsModal 选列导出(带当前筛选)。
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { App, Button, Card, Dropdown, Form, Space, Tag, Tooltip, Tree, type MenuProps } from 'antd'
import type { TreeDataNode } from 'antd'
import { useTranslation } from 'react-i18next'
import { DataTable, type DataTableHandle, type PageFetcher } from '@/components/DataTable'
import type { ProColumns } from '@ant-design/pro-components'
import { Can } from '@/components/Can'
import { SensitiveText } from '@/components/SensitiveText'
import { StatusSwitch } from '@/components/StatusSwitch'
import { DictTag } from '@/components/DictTag'
import { ImportWizard, type ImportWizardApi } from '@/components/ImportWizard'
import { ExportColumnsModal } from '@/components/ExportColumnsModal'
import { useConfirm } from '@/hooks/useConfirm'
import { useBatchDelete } from '@/hooks/useBatchDelete'
import { useHasPerm } from '@/stores/auth'
import { mfaApi, orgApi, positionApi, roleApi, userApi } from '@/api'
import { copyToClipboard } from '@/utils/clipboard'
import { buildTree, type Tree as TreeNode } from '@/utils/tree'
import { translateError } from '@/utils/error'
import { triggerBlobDownload } from '@/utils/download'
import type { ApiId, ExportColumnDef, SysOrg, UserItem } from '@/types/api'
import {
  blankForm, canDelete, canEdit, canReset, canRevealSensitive, canToggleEnabled, detailToForm,
  hasSecondaryOrgConflict, roleIdKey, toAddInput, toUpdateInput,
  type UserForm, type UserSecondaryOrgRow,
} from './userForm'
import { UserFormModal, type EditableUserFields } from './components/UserFormModal'
import { UserPasswordModals } from './components/UserPasswordModals'

type EditableFields = EditableUserFields

export default function UserPage() {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const { confirm } = useConfirm()
  const has = useHasPerm()
  const navigate = useNavigate()

  const tableRef = useRef<DataTableHandle>(null)
  const reload = useCallback(() => tableRef.current?.reload(), [])

  // ── 左侧机构树筛选:选中机构 → 作为 params.orgId 传给表格,变了自动回第 1 页(对齐 Vue 用户页左树)──
  const [orgTree, setOrgTree] = useState<TreeNode<SysOrg>[]>([])
  const [selectedOrgId, setSelectedOrgId] = useState<ApiId | null>(null)
  useEffect(() => {
    orgApi.list().then((flat) => setOrgTree(buildTree(flat))).catch((e: unknown) => message.error(translateError(e)))
  }, [message])

  // ── 批量删除(复用 hook + userApi.batchRemove;超管行禁勾见下方 rowSelection.getCheckboxProps)──
  const batch = useBatchDelete({ remove: userApi.batchRemove, refresh: reload, successMsg: t('user.deleted') })

  // 角色下拉源:拉一页足量(ponytail: 200 覆盖绝大多数系统,真超再上分页搜索)。失败静默不打断列表。
  const [roleOptions, setRoleOptions] = useState<{ label: string; value: ApiId }[]>([])
  useEffect(() => {
    roleApi
      .page({ page: 1, pageSize: 200 })
      .then(({ items }) => setRoleOptions(items.map((r) => ({ label: r.name, value: r.id }))))
      .catch((e: unknown) => message.error(translateError(e)))
  }, [message])

  // 职位/主管下拉源:同上拉一页足量;两者是配角,失败静默不打断列表(对齐 Vue)。
  const [positionOptions, setPositionOptions] = useState<{ label: string; value: ApiId }[]>([])
  const [directorOptions, setDirectorOptions] = useState<{ label: string; value: ApiId }[]>([])
  useEffect(() => {
    positionApi
      .page({ page: 1, pageSize: 200 })
      .then(({ items }) => setPositionOptions(items.map((p) => ({ label: p.name, value: p.id }))))
      .catch(() => {})
    // 主管候选就是用户自身(允许把某用户选为自己主管,后台系统无害,不加环检)
    userApi
      .page({ page: 1, pageSize: 200 })
      .then(({ items }) => setDirectorOptions(items.map((u) => ({ label: `${u.name}(${u.account})`, value: u.id }))))
      .catch(() => {})
  }, [])

  // ── 导入 / 导出 ──
  const [importOpen, setImportOpen] = useState(false)
  const [exportOpen, setExportOpen] = useState(false)
  const [exporting, setExporting] = useState(false)
  /** DataTable 不外泄搜索表单;在 fetcher 里截一份当前筛选,导出时带上。 */
  const lastQueryRef = useRef<{
    account?: string
    name?: string
    orgId?: ApiId
    sortField?: string
    sortOrder?: string
  }>({})

  /** 与后端 UserExportProfile.Columns 对齐(前端无列清单端点,照档案硬编码)。 */
  const userExportColumns: ExportColumnDef[] = useMemo(
    () => [
      { key: 'Account', title: '登录账号' },
      { key: 'Name', title: '姓名' },
      { key: 'Nickname', title: '昵称' },
      { key: 'Phone', title: '手机号' },
      { key: 'Email', title: '邮箱' },
      { key: 'Gender', title: '性别' },
      { key: 'OrgName', title: '所属机构' },
      { key: 'PositionName', title: '职位' },
      { key: 'DirectorName', title: '直属主管' },
      { key: 'Enabled', title: '启用状态' },
      { key: 'IsSuperAdmin', title: '超级管理员', defaultSelected: false },
      { key: 'CreateTime', title: '创建时间' },
    ],
    [],
  )

  const userImportApi: ImportWizardApi = useMemo(
    () => ({
      downloadTemplate: () => userApi.importTemplate(),
      preview: (file, mapping) => userApi.importPreview(file, mapping),
      validate: (rows) => userApi.importValidate(rows),
      commit: (rows, strategy) => userApi.importCommit(rows, strategy),
      errorReport: (rows) => userApi.importErrorReport(rows),
    }),
    [],
  )

  /** 导出:带当前 DataTable 筛选(含左侧机构树 orgId)+ 选中列。 */
  const onExport = async (keys: string[]) => {
    const p = lastQueryRef.current
    setExporting(true)
    try {
      const blob = await userApi.export({
        account: p.account || undefined,
        name: p.name || undefined,
        orgId: p.orgId,
        sortField: p.sortField || undefined,
        sortOrder: p.sortOrder || undefined,
        columns: keys.join(','),
      })
      triggerBlobDownload(blob, '用户导出.xlsx')
      setExportOpen(false)
      message.success(t('export.done'))
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setExporting(false)
    }
  }

  // ── 分页取数:ProTable 搜索表单值(unknown)→ userApi.page 的强类型入参 ──
  // account/name 来自搜索表单(列未设 search:false);sortField/sortOrder 来自列排序(toProTable 已映)。
  // 有意**不 memo**:pro-table 经 useRefFunction 读 request,父组件重渲染(开弹窗/roleOptions)不会触发重取;
  // 反倒是给它加 useCallback + 错误的依赖数组才会变成真 footgun。别"顺手优化"成 memo。
  const fetchUsers: PageFetcher<UserItem> = (q) => {
    const account = typeof q.account === 'string' ? q.account : undefined
    const name = typeof q.name === 'string' ? q.name : undefined
    // orgId 来自左侧机构树(经 DataTable 的 params 透传),非搜索表单。
    const orgId = typeof q.orgId === 'number' || typeof q.orgId === 'string' ? q.orgId : undefined
    lastQueryRef.current = {
      account,
      name,
      orgId,
      sortField: q.sortField,
      sortOrder: q.sortOrder,
    }
    return userApi.page({
      page: q.page,
      pageSize: q.pageSize,
      account,
      name,
      orgId,
      sortField: q.sortField,
      sortOrder: q.sortOrder,
    })
  }

  // ── 新增/编辑弹窗(FormContainer:loading/关闭由它按 onConfirm 结果接管)──
  const [form] = Form.useForm<EditableFields>()
  const [open, setOpen] = useState(false)
  const [editingId, setEditingId] = useState<ApiId | null>(null)
  // 头像现有上传控件,升级为受控 state(开弹窗同步、上传写回、save 并入 full)。存 viewUrl 签名直链,不存 id/storagePath。
  const [avatar, setAvatar] = useState<string | null>(null)
  const [roleExpiries, setRoleExpiries] = useState<Record<string, string | null>>({})
  const [sensitiveMasked, setSensitiveMasked] = useState(false)
  const nextSecondaryKeyRef = useRef(1)
  const [secondaryOrgs, setSecondaryOrgs] = useState<(UserSecondaryOrgRow & { key: number })[]>([])
  const addSecondaryOrgRow = useCallback(() => {
    const key = nextSecondaryKeyRef.current++
    setSecondaryOrgs((prev) => [...prev, { key, orgId: null, positionId: null }])
  }, [])
  const updateSecondaryOrgRow = useCallback((key: number, patch: Partial<UserSecondaryOrgRow>) => {
    setSecondaryOrgs((prev) => prev.map((row) => (row.key === key ? { ...row, ...patch } : row)))
  }, [])
  const removeSecondaryOrgRow = useCallback((key: number) => {
    setSecondaryOrgs((prev) => prev.filter((row) => row.key !== key))
  }, [])
  const watchedName = Form.useWatch('name', form) // 头像占位字母跟随姓名
  const watchedRoleIds = Form.useWatch('roleIds', form)
  const roleLabelMap = useMemo(() => {
    const map = new Map<string, string>()
    for (const opt of roleOptions) map.set(roleIdKey(opt.value), opt.label)
    return map
  }, [roleOptions])
  const selectedRoleItems = useMemo(
    () => (watchedRoleIds ?? []).map((id) => {
      const key = roleIdKey(id)
      return { id, key, label: roleLabelMap.get(key) ?? key }
    }),
    [watchedRoleIds, roleLabelMap],
  )
  const setRoleExpiry = useCallback((key: string, iso: string | null) => {
    setRoleExpiries((prev) => ({ ...prev, [key]: iso }))
  }, [])

  const openAdd = () => {
    setEditingId(null)
    const b = blankForm()
    setAvatar(b.avatar)
    setRoleExpiries(b.roleExpiries)
    setSensitiveMasked(false)
    setSecondaryOrgs([])
    form.setFieldsValue(b)
    setOpen(true)
  }
  /** 编辑:先取 detail(拿 roleIds 等完整字段回显),成功再开弹层;失败弹码不开。 */
  const openEdit = useCallback(
    async (r: UserItem) => {
      try {
        const f = detailToForm(await userApi.detail(r.id))
        setAvatar(f.avatar)
        setRoleExpiries(f.roleExpiries)
        setSensitiveMasked(f.sensitiveMasked)
        setSecondaryOrgs(
          f.secondaryOrgs.map((item) => ({ key: nextSecondaryKeyRef.current++, ...item })),
        )
        form.setFieldsValue(f)
        setEditingId(r.id)
        setOpen(true)
      } catch (e) {
        message.error(translateError(e))
      }
    },
    [form, message],
  )

  /**
   * FormContainer 的 onConfirm 协议:校验失败(抛)/API 失败(返 false)→ 不关;成功 → 返 undefined 关闭。
   * loading 与关闭都由 FormContainer 管,这里只负责校验、映射、发请求、报错。
   */
  const save = async () => {
    const v = await form.validateFields() // 校验失败抛 → FormContainer 不关
    if (hasSecondaryOrgConflict(secondaryOrgs, v.orgId)) {
      message.warning(t('user.secondaryOrgDuplicate'))
      return false
    }
    // v 含除头像、有效期与兼职部门外的全部字段;blankForm 补默认(编辑态 password 无控件)、受控 state 最后并入。
    const full: UserForm = {
      ...blankForm(),
      ...v,
      avatar,
      roleExpiries,
      sensitiveMasked,
      secondaryOrgs: secondaryOrgs.map(({ orgId, positionId }) => ({ orgId, positionId })),
    }
    try {
      if (editingId === null) {
        const out = await userApi.add(toAddInput(full))
        // 管理员没自定义口令时,系统随机口令只此一次可见 —— 不弹出来这个号谁也登不进去。
        if (!full.password) showInitialPassword(out.initialPassword, true)
      } else {
        await userApi.update(editingId, toUpdateInput(full))
      }
      message.success(t('user.saved'))
      reload()
    } catch (e) {
      message.error(translateError(e))
      return false // 留在弹层,不关
    }
  }

  const handleDelete = useCallback(
    (r: UserItem) => {
      confirm({ content: t('user.deleteConfirm', { name: r.name }), action: () => userApi.remove(r.id), successMsg: t('user.deleted') }).then(
        (ok) => { if (ok) reload() },
      )
    },
    [confirm, t, reload],
  )

  // ── 重置密码(FormContainer)+ 初始口令结果弹层(建号留空口令 / 重置 共用:明文只此一次,管理员当场转达)──
  const [resetTarget, setResetTarget] = useState<UserItem | null>(null)
  const [resetPwd, setResetPwd] = useState('')
  const [resultPwd, setResultPwd] = useState<string | null>(null)
  const [resultFromCreate, setResultFromCreate] = useState(false)
  const showInitialPassword = (pwd: string, fromCreate: boolean) => {
    setResultPwd(pwd)
    setResultFromCreate(fromCreate)
  }
  const openReset = useCallback((r: UserItem) => {
    setResetTarget(r)
    setResetPwd('')
  }, [])
  const doReset = async () => {
    if (!resetTarget) return
    try {
      const pwd = await userApi.resetPassword(resetTarget.id, resetPwd || null)
      showInitialPassword(pwd, false) // 成功:结果弹层展示,FormContainer 返 undefined 自动关重置弹层
    } catch (e) {
      message.error(translateError(e))
      return false
    }
  }
  const copyResult = async () => {
    if (!resultPwd) return
    const ok = await copyToClipboard(resultPwd)
    if (ok) message.success(t('user.copied'))
    else message.error(t('user.copyFailed'))
  }

  const clearUserMfa = useCallback(
    (r: UserItem) => {
      void confirm({
        content: t('user.clearMfaConfirm', { name: r.name }),
        action: () => mfaApi.clear({ userId: r.id }),
        successMsg: t('user.mfaCleared'),
      }).then((ok) => {
        if (ok) reload()
      })
    },
    [confirm, reload, t],
  )

  const columns = useMemo<ProColumns<UserItem>[]>(
    () => [
      { title: t('user.account'), dataIndex: 'account', sorter: true, ellipsis: true },
      { title: t('user.name'), dataIndex: 'name' },
      {
        title: t('user.phone'),
        dataIndex: 'phone',
        search: false,
        render: (_, r) => (
          <SensitiveText
            key={`phone-${String(r.id)}`}
            resetKey={String(r.id)}
            value={r.phone}
            canReveal={canRevealSensitive(has)}
            reveal={async () => (await userApi.revealSensitive(r.id)).phone}
          />
        ),
      },
      {
        title: t('user.email'),
        dataIndex: 'email',
        search: false,
        hideInTable: true,
        render: (_, r) => (
          <SensitiveText
            key={`email-${String(r.id)}`}
            resetKey={String(r.id)}
            value={r.email}
            canReveal={canRevealSensitive(has)}
            reveal={async () => (await userApi.revealSensitive(r.id)).email}
          />
        ),
      },
      { title: t('user.gender'), dataIndex: 'gender', search: false, width: 80, render: (_, r) => <DictTag typeCode="gender" value={r.gender} /> },
      {
        title: t('user.org'),
        dataIndex: 'orgName',
        search: false,
        render: (_, r) => {
          const sec = r.secondaryOrgs ?? []
          if (sec.length === 0) return r.orgName || '—'
          const formatLabel = (x: { orgId: ApiId; orgName?: string | null; positionName?: string | null }) =>
            (x.orgName || String(x.orgId)) + (x.positionName ? `·${x.positionName}` : '')
          const visible = sec.slice(0, 2)
          const rest = sec.slice(2)
          return (
            <Space size={4} wrap>
              <span>{r.orgName || '—'}</span>
              {visible.map((x) => (
                <Tag key={String(x.orgId)} color="blue" variant="filled">
                  {formatLabel(x)}
                </Tag>
              ))}
              {rest.length > 0 ? (
                <Tooltip title={rest.map(formatLabel).join('、')}>
                  <Tag>+{rest.length}</Tag>
                </Tooltip>
              ) : null}
            </Space>
          )
        },
      },
      {
        title: t('common.status'), dataIndex: 'enabled', search: false, width: 90,
        render: (_, r) => (
          <StatusSwitch
            value={r.enabled}
            disabled={!canToggleEnabled(r, has)}
            confirm={(next) => (next ? null : t('user.disableConfirm', { name: r.name }))}
            request={(next) => userApi.setEnabled(r.id, next)}
            onChange={reload}
          />
        ),
      },
      {
        title: t('user.superAdmin'), dataIndex: 'isSuperAdmin', search: false, width: 90,
        render: (_, r) => (r.isSuperAdmin ? <Tag color="warning">{t('user.superAdmin')}</Tag> : '—'),
      },
      {
        title: t('user.remark'), dataIndex: 'remark', search: false, hideInTable: true, ellipsis: true,
        render: (_, r) => r.remark || '—',
      },
      { title: t('user.createTime'), dataIndex: 'createTime', search: false, sorter: true },
      {
        // 操作:编辑/删除外露;重置密码、解绑验证器进「更多」(放操作列末尾)。
        title: t('common.operation'), key: 'op', search: false, hideInSetting: true, width: 160, fixed: 'right',
        render: (_, r) => {
          const moreItems = ([
            has('GET:/api/v1/sys/rbac/insight/overview') && has('GET:/api/v1/sys/rbac/insight/user/{id}')
              ? { key: 'insight', label: t('user.permissionInsight') }
              : null,
            canReset(r, has) ? { key: 'resetPassword', label: t('user.resetPassword') } : null,
            r.totpEnabled && has('POST:/api/v1/sys/mfa/clear')
              ? { key: 'clearMfa', label: t('user.clearMfa') }
              : null,
          ] as MenuProps['items'])!.filter(Boolean)
          const onMore: MenuProps['onClick'] = ({ key }) => {
            if (key === 'insight') navigate(`/system/permission-insight?focus=user:${String(r.id)}`)
            else if (key === 'resetPassword') openReset(r)
            else if (key === 'clearMfa') void clearUserMfa(r)
          }
          return (
            <Space size={4}>
              {canEdit(r, has) && <Button type="link" size="small" onClick={() => openEdit(r)}>{t('common.edit')}</Button>}
              {canDelete(r, has) && <Button type="link" size="small" danger onClick={() => handleDelete(r)}>{t('common.delete')}</Button>}
              {moreItems!.length > 0 && (
                <Dropdown menu={{ items: moreItems, onClick: onMore }} trigger={['click']}>
                  <Button type="link" size="small">{t('common.more')}</Button>
                </Dropdown>
              )}
            </Space>
          )
        },
      },
    ],
    [t, has, reload, openEdit, openReset, handleDelete, clearUserMfa, navigate],
  )

  return (
    <>
      {/* 左机构树侧栏(固定 200px)+ 右用户表(占满剩余);点机构过滤右表。对齐 Vue 用户页 .user-layout。 */}
      <div style={{ display: 'flex', gap: 12, alignItems: 'flex-start' }}>
        <Card
          size="small"
          title={t('user.org')}
          extra={
            selectedOrgId != null ? (
              <Button type="link" size="small" onClick={() => setSelectedOrgId(null)}>{t('user.allOrgs')}</Button>
            ) : null
          }
          style={{ flex: '0 0 200px', alignSelf: 'stretch' }}
        >
          <Tree
            blockNode
            treeData={orgTree as unknown as TreeDataNode[]}
            fieldNames={{ title: 'name', key: 'id', children: 'children' }}
            selectedKeys={selectedOrgId == null ? [] : [selectedOrgId]}
            onSelect={(keys) => setSelectedOrgId(keys.length ? (keys[0] as ApiId) : null)}
          />
        </Card>

        <div style={{ flex: 1, minWidth: 0 }}>
          <DataTable<UserItem>
            ref={tableRef}
            columns={columns}
            fetcher={fetchUsers}
            persistKey="sys-user"
            params={{ orgId: selectedOrgId ?? undefined }}
            rowSelection={{
              selectedRowKeys: batch.selectedKeys,
              onChange: batch.setSelectedKeys,
              getCheckboxProps: (r) => ({ disabled: r.isSuperAdmin }), // 超管禁勾(自锁保护,对齐行内禁删)
            }}
            toolbar={
              <Space>
                <Can code="POST:/api/v1/sys/user">
                  <Button type="primary" onClick={openAdd}>{t('common.add')}</Button>
                </Can>
                <Can code="POST:/api/v1/sys/user/batch-delete">
                  <Button danger disabled={!batch.hasSelection} onClick={batch.run}>{t('common.batchDelete')}</Button>
                </Can>
                {/* §6.2 权限码一字不差:导入入口 = preview;导出 = export */}
                <Can code="POST:/api/v1/sys/user/import/preview">
                  <Button onClick={() => setImportOpen(true)}>{t('import.button')}</Button>
                </Can>
                <Can code="GET:/api/v1/sys/user/export">
                  <Button onClick={() => setExportOpen(true)}>{t('export.button')}</Button>
                </Can>
              </Space>
            }
          />
        </div>
      </div>

      <UserFormModal
        open={open}
        onOpenChange={setOpen}
        editingId={editingId}
        form={form}
        onConfirm={save}
        avatar={avatar}
        onAvatarChange={setAvatar}
        watchedName={watchedName}
        sensitiveMasked={sensitiveMasked}
        positionOptions={positionOptions}
        directorOptions={directorOptions}
        roleOptions={roleOptions}
        secondaryOrgs={secondaryOrgs}
        onAddSecondaryOrg={addSecondaryOrgRow}
        onUpdateSecondaryOrg={updateSecondaryOrgRow}
        onRemoveSecondaryOrg={removeSecondaryOrgRow}
        selectedRoleItems={selectedRoleItems}
        roleExpiries={roleExpiries}
        onRoleExpiryChange={setRoleExpiry}
      />

      <UserPasswordModals
        resetOpen={resetTarget !== null}
        onResetOpenChange={(o) => { if (!o) setResetTarget(null) }}
        resetPwd={resetPwd}
        onResetPwdChange={setResetPwd}
        onConfirmReset={doReset}
        resultPwd={resultPwd}
        resultFromCreate={resultFromCreate}
        onCloseResult={() => setResultPwd(null)}
        onCopyResult={() => void copyResult()}
      />

      <ImportWizard
        open={importOpen}
        onOpenChange={setImportOpen}
        api={userImportApi}
        templateFileName="用户导入模板.xlsx"
        errorReportFileName="用户导入错误报告.xlsx"
        onDone={reload}
      />
      <ExportColumnsModal
        open={exportOpen}
        onOpenChange={setExportOpen}
        columns={userExportColumns}
        loading={exporting}
        onConfirm={onExport}
      />
    </>
  )
}

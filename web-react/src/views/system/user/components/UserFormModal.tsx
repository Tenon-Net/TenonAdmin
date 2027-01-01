import { Button, Col, DatePicker, Form, Input, Row, Select, Space, Switch, Typography, type FormInstance } from 'antd'
import { DeleteOutlined, PlusOutlined } from '@ant-design/icons'
import dayjs from 'dayjs'
import { useTranslation } from 'react-i18next'
import { DictSelect } from '@/components/DictSelect'
import { FormContainer } from '@/components/FormContainer'
import { ImageUpload } from '@/components/ImageUpload'
import { OrgTreeSelect } from '@/components/OrgTreeSelect'
import type { ApiId } from '@/types/api'
import type { UserForm, UserSecondaryOrgRow } from '../userForm'

/** 弹窗表单里有编辑控件的字段；avatar、roleExpiries、sensitiveMasked 与 secondaryOrgs 经受控 state 管理，save 时并回。 */
export type EditableUserFields = Omit<UserForm, 'avatar' | 'roleExpiries' | 'sensitiveMasked' | 'secondaryOrgs'>

export interface UserFormModalProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  editingId: ApiId | null
  form: FormInstance<EditableUserFields>
  onConfirm: () => Promise<boolean | void>
  avatar: string | null
  onAvatarChange: (avatar: string | null) => void
  watchedName?: string
  sensitiveMasked: boolean
  positionOptions: { label: string; value: ApiId }[]
  directorOptions: { label: string; value: ApiId }[]
  roleOptions: { label: string; value: ApiId }[]
  secondaryOrgs: (UserSecondaryOrgRow & { key: number })[]
  onAddSecondaryOrg: () => void
  onUpdateSecondaryOrg: (key: number, patch: Partial<UserSecondaryOrgRow>) => void
  onRemoveSecondaryOrg: (key: number) => void
  selectedRoleItems: { id: ApiId; key: string; label: string }[]
  roleExpiries: Record<string, string | null>
  onRoleExpiryChange: (key: string, iso: string | null) => void
}

/** 用户管理页的新增/编辑弹层表单（含兼职机构行、临时角色到期时间与头像裁剪上传）。 */
export function UserFormModal({
  open,
  onOpenChange,
  editingId,
  form,
  onConfirm,
  avatar,
  onAvatarChange,
  watchedName,
  sensitiveMasked,
  positionOptions,
  directorOptions,
  roleOptions,
  secondaryOrgs,
  onAddSecondaryOrg,
  onUpdateSecondaryOrg,
  onRemoveSecondaryOrg,
  selectedRoleItems,
  roleExpiries,
  onRoleExpiryChange,
}: UserFormModalProps) {
  const { t } = useTranslation()

  return (
    <FormContainer
      open={open}
      onOpenChange={onOpenChange}
      title={editingId === null ? t('user.addTitle') : t('user.editTitle')}
      width={720}
      onConfirm={onConfirm}
    >
      {/* 两列栅格(对齐 Vue):相关字段成对排,头像整行;账号编辑时禁改并占整行。定宽 label 让半行/整行项对齐。 */}
      <Form form={form} labelCol={{ flex: '96px' }} wrapperCol={{ flex: 1 }} style={{ marginTop: 12 }}>
        <Row gutter={16}>
          <Col xs={24} sm={editingId === null ? 12 : 24}>
            <Form.Item
              name="account" label={t('user.account')}
              rules={[{ required: true, whitespace: true, message: t('user.accountRequired') }]}
            >
              {/* 账号建后不可改(后端也拒);编辑时置灰 */}
              <Input disabled={editingId !== null} placeholder={t('user.account')} />
            </Form.Item>
          </Col>
          {editingId === null && (
            <Col xs={24} sm={12}>
              <Form.Item name="password" label={t('user.password')}>
                <Input.Password placeholder={t('user.passwordHint')} />
              </Form.Item>
            </Col>
          )}
          <Col xs={24} sm={12}>
            <Form.Item
              name="name" label={t('user.name')}
              rules={[{ required: true, whitespace: true, message: t('user.nameRequired') }]}
            >
              <Input placeholder={t('user.name')} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="nickname" label={t('user.nickname')}>
              <Input placeholder={t('user.nicknamePlaceholder')} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="gender" label={t('user.gender')}>
              <DictSelect typeCode="gender" allowClear placeholder={t('user.genderPlaceholder')} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item
              name="phone"
              label={t('user.phone')}
              extra={editingId !== null && sensitiveMasked ? t('user.sensitiveMaskedHint') : undefined}
              rules={
                editingId !== null && sensitiveMasked
                  ? []
                  : [{ validator: (_, v: string) => (!v || /^1[3-9]\d{9}$/.test(v) ? Promise.resolve() : Promise.reject(new Error(t('user.phoneInvalid')))) }]
              }
            >
              <Input disabled={editingId !== null && sensitiveMasked} placeholder={t('user.phonePlaceholder')} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item
              name="tel"
              label={t('user.tel')}
              extra={editingId !== null && sensitiveMasked ? t('user.sensitiveMaskedHint') : undefined}
            >
              <Input
                type="tel"
                maxLength={32}
                disabled={editingId !== null && sensitiveMasked}
                placeholder={t('user.telPlaceholder')}
              />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item
              name="email"
              label={t('user.email')}
              extra={editingId !== null && sensitiveMasked ? t('user.sensitiveMaskedHint') : undefined}
              rules={
                editingId !== null && sensitiveMasked
                  ? []
                  : [{ validator: (_, v: string) => (!v || /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(v) ? Promise.resolve() : Promise.reject(new Error(t('user.emailInvalid')))) }]
              }
            >
              <Input disabled={editingId !== null && sensitiveMasked} placeholder={t('user.emailPlaceholder')} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="orgId" label={t('user.org')}>
              <OrgTreeSelect placeholder={t('user.orgPlaceholder')} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="positionId" label={t('user.position')}>
              <Select allowClear placeholder={t('user.positionPlaceholder')} options={positionOptions} />
            </Form.Item>
          </Col>
          <Col span={24}>
            <Form.Item label={t('user.secondaryOrgs')}>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                {secondaryOrgs.map((row) => (
                  <div key={row.key} style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                    <OrgTreeSelect
                      size="small"
                      style={{ flex: 1, minWidth: 170 }}
                      value={row.orgId ?? undefined}
                      placeholder={t('user.secondaryOrgPlaceholder')}
                      onChange={(val) => onUpdateSecondaryOrg(row.key, { orgId: (val as ApiId | undefined) ?? null })}
                    />
                    <Select
                      size="small"
                      allowClear
                      style={{ flex: 1, minWidth: 150 }}
                      value={row.positionId ?? undefined}
                      placeholder={t('user.secondaryPositionPlaceholder')}
                      options={positionOptions}
                      onChange={(val) => onUpdateSecondaryOrg(row.key, { positionId: (val as ApiId | undefined) ?? null })}
                    />
                    <Button
                      type="text"
                      danger
                      size="small"
                      aria-label={t('common.delete')}
                      icon={<DeleteOutlined />}
                      onClick={() => onRemoveSecondaryOrg(row.key)}
                    />
                  </div>
                ))}
                <div>
                  <Button type="dashed" size="small" icon={<PlusOutlined />} onClick={onAddSecondaryOrg}>
                    {t('user.addSecondaryOrg')}
                  </Button>
                </div>
              </div>
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="directorId" label={t('user.director')}>
              {/* antd v6:optionFilterProp 收进 showSearch 对象(顶层写法已废弃) */}
              <Select showSearch={{ optionFilterProp: 'label' }} allowClear placeholder={t('user.directorPlaceholder')} options={directorOptions} />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="roleIds" label={t('user.roles')}>
              <Select mode="multiple" allowClear placeholder={t('user.rolesPlaceholder')} options={roleOptions} />
            </Form.Item>
          </Col>
          {selectedRoleItems.length > 0 && (
            <Col span={24}>
              <Form.Item label={t('user.roleExpiry')} labelCol={{ span: 3 }} wrapperCol={{ span: 21 }}>
                <div
                  style={{
                    display: 'flex',
                    flexDirection: 'column',
                    gap: 8,
                    padding: '8px 10px',
                    borderRadius: 6,
                    background: 'var(--ant-color-fill-quaternary)',
                  }}
                >
                  {selectedRoleItems.map((item) => {
                    const iso = roleExpiries[item.key] ?? null
                    return (
                      <div
                        key={item.key}
                        style={{
                          display: 'flex',
                          alignItems: 'center',
                          justifyContent: 'space-between',
                          gap: 10,
                          flexWrap: 'wrap',
                        }}
                      >
                        <Typography.Text strong style={{ fontSize: 'var(--font-size-sm)' }}>
                          {item.label}
                        </Typography.Text>
                        <Space size={6} wrap>
                          <DatePicker
                            showTime
                            size="small"
                            allowClear
                            value={iso ? dayjs(iso) : null}
                            disabledDate={(d) => d.isBefore(dayjs().startOf('day'))}
                            placeholder={t('user.roleExpiryPlaceholder')}
                            onChange={(d) => onRoleExpiryChange(item.key, d ? d.toDate().toISOString() : null)}
                          />
                          <Button
                            size="small"
                            onClick={() => onRoleExpiryChange(item.key, dayjs().add(7, 'day').toDate().toISOString())}
                          >
                            {t('user.roleExpiryPreset7d')}
                          </Button>
                          <Button
                            size="small"
                            onClick={() => onRoleExpiryChange(item.key, dayjs().add(30, 'day').toDate().toISOString())}
                          >
                            {t('user.roleExpiryPreset30d')}
                          </Button>
                          {iso && (
                            <Button size="small" type="text" onClick={() => onRoleExpiryChange(item.key, null)}>
                              {t('user.roleExpiryClear')}
                            </Button>
                          )}
                        </Space>
                      </div>
                    )
                  })}
                </div>
              </Form.Item>
            </Col>
          )}
          <Col xs={24} sm={12}>
            <Form.Item name="enabled" label={t('common.status')} valuePropName="checked">
              <Switch />
            </Form.Item>
          </Col>
          <Col xs={24} sm={12}>
            <Form.Item name="forceTotp" label={t('user.forceTotp')} valuePropName="checked">
              <Switch />
            </Form.Item>
          </Col>
          {editingId != null && (
            <Col xs={24} sm={12}>
              <Form.Item name="totpEnabled" label={t('user.totpBound')} valuePropName="checked">
                <Switch disabled />
              </Form.Item>
            </Col>
          )}
          <Col span={24}>
            <Form.Item name="remark" label={t('user.remark')}>
              <Input.TextArea
                autoSize={{ minRows: 2, maxRows: 4 }}
                maxLength={256}
                showCount
                placeholder={t('user.remarkPlaceholder')}
              />
            </Form.Item>
          </Col>
          <Col span={24}>
            {/* 头像:受控 state，接入带圆形裁剪的 ImageUpload，存 viewUrl 签名直链。 */}
            <Form.Item label={t('user.avatar')}>
              <ImageUpload
                value={avatar}
                onChange={(v) => onAvatarChange(typeof v === 'string' ? v : null)}
                shape="circle"
                size={56}
                crop
                placeholderText={watchedName?.trim()?.[0]?.toUpperCase() || '?'}
              />
            </Form.Item>
          </Col>
        </Row>
      </Form>
    </FormContainer>
  )
}

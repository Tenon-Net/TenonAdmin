import { Button, Form, Input, Modal } from 'antd'
import { useTranslation } from 'react-i18next'
import { FormContainer } from '@/components/FormContainer'

export interface UserPasswordModalsProps {
  resetOpen: boolean
  onResetOpenChange: (open: boolean) => void
  resetPwd: string
  onResetPwdChange: (pwd: string) => void
  onConfirmReset: () => Promise<boolean | void>
  resultPwd: string | null
  resultFromCreate: boolean
  onCloseResult: () => void
  onCopyResult: () => void
}

/** 用户管理页共用的「重置密码」表单弹层与「一次性初始口令结果」展示弹层。 */
export function UserPasswordModals({
  resetOpen,
  onResetOpenChange,
  resetPwd,
  onResetPwdChange,
  onConfirmReset,
  resultPwd,
  resultFromCreate,
  onCloseResult,
  onCopyResult,
}: UserPasswordModalsProps) {
  const { t } = useTranslation()

  return (
    <>
      <FormContainer
        open={resetOpen}
        onOpenChange={onResetOpenChange}
        title={t('user.resetPassword')}
        width={420}
        onConfirm={onConfirmReset}
      >
        <Form labelCol={{ span: 7 }} wrapperCol={{ span: 17 }} style={{ marginTop: 12 }}>
          <Form.Item label={t('user.newPassword')}>
            <Input.Password
              value={resetPwd}
              onChange={(e) => onResetPwdChange(e.target.value)}
              placeholder={t('user.newPasswordHint')}
            />
          </Form.Item>
        </Form>
      </FormContainer>

      {/* 初始口令结果(只读可复制):建号留空口令 / 重置密码 共用 —— 信息展示,非表单,保持原生 Modal */}
      <Modal
        open={resultPwd !== null}
        title={resultFromCreate ? t('user.createDone') : t('user.resetDone')}
        width={420}
        onOk={onCloseResult}
        onCancel={onCloseResult}
        cancelButtonProps={{ style: { display: 'none' } }}
        okText={t('common.confirm')}
      >
        <p style={{ marginBottom: 12, color: 'var(--color-text-secondary, #888)' }}>{t('user.resetDoneHint')}</p>
        <Input
          readOnly
          value={resultPwd ?? ''}
          suffix={<Button type="link" size="small" style={{ padding: 0 }} onClick={onCopyResult}>{t('user.copy')}</Button>}
        />
      </Modal>
    </>
  )
}

import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Button, Drawer, Modal, Space } from 'antd'
import { useTranslation } from 'react-i18next'
import { useAppStore, type FormStyle } from '@/stores/app'
import { useCachedPageActive } from '@/layouts/CachedPageActive'
import './form-container.css'

/**
 * onConfirm 协议:跑完 onConfirm 后**是否关闭**。抽成纯函数,变异钉住 `!== false` 与 catch→false 两处判定。
 *   - 无 onConfirm → 直接关(true)
 *   - onConfirm resolve(false) → 不关(表单校验放 onConfirm 首行,失败 `return false` 即挡住关闭)
 *   - onConfirm 抛错 → 不关(false;API 错误 toast 由业务 onConfirm 内负责)
 *   - 其余(含 resolve(undefined)/resolve(true))→ 关
 */
export async function shouldCloseAfterConfirm(onConfirm?: () => unknown | Promise<unknown>): Promise<boolean> {
  if (!onConfirm) return true
  try {
    return (await onConfirm()) !== false
  } catch {
    return false
  }
}

export interface FormContainerProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  title: string
  /** 不传 → 跟随 app.formStyle 全局偏好(设置抽屉可切) */
  variant?: FormStyle
  /** 实际生效 min(width, 90vw) */
  width?: number
  /** 见 shouldCloseAfterConfirm 协议;不传则确认钮直接关闭 */
  onConfirm?: () => unknown | Promise<unknown>
  confirmText?: string
  cancelText?: string
  /** 隐藏取消按钮(如一次性凭据展示弹窗只有一个明确确认出口) */
  hideCancel?: boolean
  /** 确认按钮使用危险语义色(如取消投递等不可逆操作) */
  confirmDanger?: boolean
  /** 默认 false:表单防误触丢输入 */
  maskClosable?: boolean
  /**
   * 垂直居中(仅 modal 形态)。antd Modal 默认 `top: 100px`,高表单会白白少掉 100px 可用高度而多出滚动;
   * Naive 的 n-modal 本来就是居中的,所以这也是把 React 侧对齐 Vue 侧的开关。矮表单不必开。
   */
  centered?: boolean
  children: ReactNode
}

/**
 * 弹窗/抽屉二合一表单容器:消化 CRUD 页「saving state + 手写 footer + Modal 包装」样板。
 * 形态默认跟随全局偏好(app.formStyle),variant 按实例覆盖。**onConfirm owns loading + close**:
 * 确认钮自动 loading,提交中禁止一切关闭途径(esc/遮罩/关闭钮/取消钮),防中途关闭致状态错乱。
 * 对齐 Vue 侧 FormContainer；缓存页失活时通过 useCachedPageActive 强制收起，避免隐藏页残留弹层。
 */
export function FormContainer({
  open, onOpenChange, title, variant, width, onConfirm, confirmText, cancelText, hideCancel, confirmDanger, maskClosable, centered, children,
}: FormContainerProps) {
  const { t } = useTranslation()
  const mode = useAppStore((s) => variant ?? s.formStyle)
  const [loading, setLoading] = useState(false)
  const active = useCachedPageActive()
  const inactiveCloseSent = useRef(false)

  useEffect(() => {
    if (active || !open) {
      inactiveCloseSent.current = false
      return
    }
    if (!inactiveCloseSent.current) {
      inactiveCloseSent.current = true
      onOpenChange(false)
    }
  }, [active, onOpenChange, open])

  const close = () => { if (!loading) onOpenChange(false) }
  async function handleConfirm() {
    setLoading(true)
    try {
      if (await shouldCloseAfterConfirm(onConfirm)) onOpenChange(false)
    } finally {
      setLoading(false)
    }
  }

  // 窄屏不溢出:min(width, 90vw)。表单弹层极少需要跟随实时 resize,渲染时读一次即可。
  const vw = typeof window !== 'undefined' ? window.innerWidth : 0
  const w = vw ? Math.min(width ?? 560, Math.round(vw * 0.9)) : (width ?? 560)
  const maskClose = (maskClosable ?? false) && !loading

  if (mode === 'modal') {
    return (
      <Modal
        rootClassName="form-container-motion"
        open={open}
        title={title}
        width={w}
        centered={centered}
        confirmLoading={loading}
        okText={confirmText ?? t('common.confirm')}
        cancelText={cancelText ?? t('common.cancel')}
        onOk={handleConfirm}
        onCancel={close}
        mask={{ closable: maskClose }}
        keyboard={!loading}
        closable={!loading}
        okButtonProps={{ danger: confirmDanger }}
        cancelButtonProps={{ disabled: loading, style: hideCancel ? { display: 'none' } : undefined }}
        destroyOnHidden
      >
        {children}
      </Modal>
    )
  }
  return (
    <Drawer
      rootClassName="form-container-motion"
      open={open}
      title={title}
      size={w}
      onClose={close}
      mask={{ closable: maskClose }}
      keyboard={!loading}
      closable={!loading}
      destroyOnHidden
      footer={
        <Space style={{ display: 'flex', justifyContent: 'flex-end' }}>
          {!hideCancel && (
            <Button disabled={loading} onClick={close}>
              {cancelText ?? t('common.cancel')}
            </Button>
          )}
          <Button type="primary" danger={confirmDanger} loading={loading} onClick={handleConfirm}>
            {confirmText ?? t('common.confirm')}
          </Button>
        </Space>
      }
    >
      {children}
    </Drawer>
  )
}

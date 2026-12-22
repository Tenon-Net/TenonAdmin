import { Tag, Tooltip } from 'antd'
import { useTranslation } from 'react-i18next'
import { AppIcon } from '@/components/AppIcon'
import type { ApiId } from '@/types/api'
import { idKey, type RoleMenuModuleBranch } from '../insightModel'

interface RelationModuleGrantBodyProps {
  module: RoleMenuModuleBranch
  canInspectMenu: boolean
  onSelectMenu: (id: ApiId) => void
  /** 仅用户视角传入：用于展示来源角色提示与多角色共享角标。 */
  sourceRolesByMenu?: Map<string, string[]>
}

/** 权限关系树模块内的页面与按钮胶囊列表（用户视角与角色视角共用）。 */
export function RelationModuleGrantBody({
  module,
  canInspectMenu,
  onSelectMenu,
  sourceRolesByMenu,
}: RelationModuleGrantBodyProps) {
  const { t } = useTranslation()

  const sharedCount = (menuId: ApiId) => (sourceRolesByMenu?.get(idKey(menuId)) ?? []).length
  const menuRoleTooltip = (menuId: ApiId) => {
    const roles = sourceRolesByMenu?.get(idKey(menuId)) ?? []
    if (roles.length > 1) return t('permissionInsight.graph.sharedByRoles', { roles: roles.join('、') })
    return t('permissionInsight.graph.soleRoleTip')
  }

  const renderButton = (btn: RoleMenuModuleBranch['directButtons'][number], markSensitive: boolean) => {
    const count = sharedCount(btn.id)
    const button = (
      <button
        key={idKey(btn.id)}
        type="button"
        className={`pi-leaf-pill${markSensitive && btn.isHighSensitivity ? ' sensitive' : ''}${!btn.enabled ? ' disabled' : ''}`}
        onClick={() => canInspectMenu && onSelectMenu(btn.id)}
      >
        <span>{btn.title}</span>
        {!btn.enabled && <span className="pi-disabled-tag">{t('permissionInsight.graph.disabled')}</span>}
        {sourceRolesByMenu && count > 1 && <span className="pi-shared-mark">×{count}</span>}
      </button>
    )
    if (!sourceRolesByMenu) return button
    return (
      <Tooltip
        key={idKey(btn.id)}
        title={
          <div>
            <div className="pi-mono">{btn.permission || btn.title}</div>
            <div>{menuRoleTooltip(btn.id)}</div>
          </div>
        }
      >
        {button}
      </Tooltip>
    )
  }

  return (
    <>
      {module.directButtons.length > 0 && (
        <div className="pi-pill-wrap">{module.directButtons.map((btn) => renderButton(btn, false))}</div>
      )}

      {module.pages.map((page) => (
        <div key={idKey(page.menu.id)} className="pi-leaf-page-row">
          <button
            type="button"
            className={`pi-leaf-page-btn${!page.menu.enabled ? ' disabled' : ''}`}
            onClick={() => canInspectMenu && onSelectMenu(page.menu.id)}
          >
            {page.menu.icon && <AppIcon icon={page.menu.icon} size={14} />}
            <span>{page.menu.title}</span>
            {!page.menu.enabled && (
              <Tag variant="filled" color="error" style={{ marginInlineEnd: 0 }}>
                {t('permissionInsight.graph.disabled')}
              </Tag>
            )}
            {sourceRolesByMenu && sharedCount(page.menu.id) > 1 && (
              <span className="pi-shared-mark">×{sharedCount(page.menu.id)}</span>
            )}
          </button>
          {page.buttons.length > 0 && (
            <div className="pi-pill-wrap">{page.buttons.map((btn) => renderButton(btn, true))}</div>
          )}
        </div>
      ))}
    </>
  )
}

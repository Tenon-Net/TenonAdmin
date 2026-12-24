import { AppIcon } from '@/components/AppIcon'
import type { ApiId, InsightUserItem } from '@/types/api'
import { idKey } from '../insightModel'

interface RelationUserPillsProps {
  users: InsightUserItem[]
  canInspectUser: boolean
  onSelectUser: (id: ApiId) => void
  boxed?: boolean
}

/** 权限关系树共用的持有用户胶囊列表（角色视角与菜单反查视角复用）。 */
export function RelationUserPills({ users, canInspectUser, onSelectUser, boxed = false }: RelationUserPillsProps) {
  return (
    <div className={boxed ? 'pi-holder-group-box' : 'pi-pill-wrap'}>
      {users.map((u) => (
        <button
          key={idKey(u.id)}
          type="button"
          className={`pi-user-pill${!u.enabled ? ' disabled' : ''}`}
          onClick={() => canInspectUser && onSelectUser(u.id)}
        >
          <AppIcon icon="ph:user-circle-duotone" size={14} />
          <span>{u.name}</span>
          <span className="pi-pill-account">{u.account}</span>
        </button>
      ))}
    </div>
  )
}

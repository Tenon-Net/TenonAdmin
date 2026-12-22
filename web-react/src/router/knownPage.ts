import { viewGlob } from './viewGlob'

// 已登录但菜单里没有这条路由时，命中真实页面应是 403，而不是「页面不存在」。
const pageKeys = new Set(
  Object.keys(viewGlob).map((key) => key.replace(/^\/src\/views\//, '').replace(/\.tsx$/, '')),
)

/** 路径对应一份真实页面（含 index），但当前用户的动态路由没有把它挂出来。 */
export function isKnownPagePath(pathname: string): boolean {
  const trimmed = pathname.replace(/^\/+/, '').replace(/\/+$/, '')
  if (!trimmed || trimmed.split('/').some((part) => part === '..' || part === 'components')) return false
  return pageKeys.has(trimmed) || pageKeys.has(`${trimmed}/index`)
}

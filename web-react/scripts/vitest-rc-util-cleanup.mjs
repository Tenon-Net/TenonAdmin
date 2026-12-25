import { createRequire } from 'node:module'

// @rc-component/util@1.13.0 的 useDelayState 未在组件卸载时清理 setTimeout / rAF：
// antd Form.Item(useDebounce) 等组件卸载后残留 10ms 定时器，若在 Vitest happy-dom
// teardown 销毁 window 后触发 setState，会抛出 ReferenceError: window is not defined。
// 在测试启动阶段为 CJS 入口补上 unmount 清理（行为与上游一致，仅增加卸载取消）。
const nodeRequire = createRequire(import.meta.url)
const React = nodeRequire('react')
const useDelayStateMod = nodeRequire('@rc-component/util/lib/hooks/useDelayState')
const rcRaf = nodeRequire('@rc-component/util/lib/raf').default

useDelayStateMod.default = function useDelayStateWithCleanup(defaultValue) {
  const [value, setValue] = React.useState(defaultValue)
  const delayRef = React.useRef(null)

  const cancelPending = React.useCallback(() => {
    if (!delayRef.current) return
    const [isRaf, id] = delayRef.current
    if (isRaf) rcRaf.cancel(id)
    else clearTimeout(id)
    delayRef.current = null
  }, [])

  React.useEffect(() => cancelPending, [cancelPending])

  const setDelayValue = React.useCallback((nextValue, immediatelyOrDelay) => {
    const delayConfig = immediatelyOrDelay || { frame: 1 }
    cancelPending()
    if (delayConfig === true) {
      setValue(nextValue)
    } else if ('ms' in delayConfig) {
      delayRef.current = [false, setTimeout(() => {
        delayRef.current = null
        setValue(nextValue)
      }, delayConfig.ms)]
    } else {
      delayRef.current = [true, rcRaf(() => {
        delayRef.current = null
        setValue(nextValue)
      }, delayConfig.frame)]
    }
  }, [cancelPending])

  return [value, setDelayValue]
}

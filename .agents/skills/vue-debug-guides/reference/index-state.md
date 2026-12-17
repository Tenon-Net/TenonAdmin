# 响应式、计算属性和监听器

### Reactivity
- Tracing unexpected re-renders and state updates → See [reactivity-debugging-hooks](reactivity-debugging-hooks.md)
- Ref values not updating due to missing .value access → See [ref-value-access](ref-value-access.md)
- State stops updating after destructuring reactive objects → See [reactive-destructuring](reactive-destructuring.md)
- Refs inside arrays, Maps, or Sets not unwrapping → See [refs-in-collections-need-value](refs-in-collections-need-value.md)
- Nested refs rendering as [object Object] in templates → See [template-ref-unwrapping-top-level](template-ref-unwrapping-top-level.md)
- Reactive proxy identity comparisons always return false → See [reactivity-proxy-identity-hazard](reactivity-proxy-identity-hazard.md)
- Third-party instances breaking when proxied → See [reactivity-markraw-for-non-reactive](reactivity-markraw-for-non-reactive.md)
- Watchers only firing once per tick unexpectedly → See [reactivity-same-tick-batching](reactivity-same-tick-batching.md)

### Computed
- Computed getter triggers mutations or requests unexpectedly → See [computed-no-side-effects](computed-no-side-effects.md)
- Mutating computed values causes changes to disappear → See [computed-return-value-readonly](computed-return-value-readonly.md)
- Computed value never updates after conditional logic → See [computed-conditional-dependencies](computed-conditional-dependencies.md)
- Sorting or reversing arrays breaks original state → See [computed-array-mutation](computed-array-mutation.md)
- Passing parameters to computed properties fails → See [computed-no-parameters](computed-no-parameters.md)

### Watchers
- Async operations overwriting with stale data → See [watch-async-cleanup](watch-async-cleanup.md)
- Creating watchers inside async callbacks → See [watch-async-creation-memory-leak](watch-async-creation-memory-leak.md)
- Watcher never triggers for reactive object properties → See [watch-reactive-property-getter](watch-reactive-property-getter.md)
- Async watchEffect misses dependencies after await → See [watcheffect-async-dependency-tracking](watcheffect-async-dependency-tracking.md)
- DOM reads are stale inside watcher callbacks → See [watch-flush-timing](watch-flush-timing.md)
- Deep watchers report identical old/new values → See [watch-deep-same-object-reference](watch-deep-same-object-reference.md)
- watchEffect runs before template refs update → See [watcheffect-flush-post-for-refs](watcheffect-flush-post-for-refs.md)

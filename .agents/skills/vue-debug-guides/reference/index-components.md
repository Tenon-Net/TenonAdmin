# 组件、属性、事件声明和模板

### Components
- Child component throws "component not found" error → See [local-components-not-in-descendants](local-components-not-in-descendants.md)
- Click listener doesn't fire on custom component → See [click-events-on-components](click-events-on-components.md)
- Parent can't access child ref data in script setup → See [component-ref-requires-defineexpose](component-ref-requires-defineexpose.md)
- HTML template parsing breaks Vue component syntax → See [in-dom-template-parsing-caveats](in-dom-template-parsing-caveats.md)
- Wrong component renders due to naming collisions → See [component-naming-conflicts](component-naming-conflicts.md)
- Parent styles don't apply to multi-root component → See [multi-root-component-class-attrs](multi-root-component-class-attrs.md)

### Props & Emits
- Variables referenced in defineProps cause errors → See [prop-defineprops-scope-limitation](prop-defineprops-scope-limitation.md)
- Component emits undeclared event causing warnings → See [declare-emits-for-documentation](declare-emits-for-documentation.md)
- defineEmits used inside function or conditional → See [defineEmits-must-be-top-level](defineEmits-must-be-top-level.md)
- defineEmits has both type and runtime arguments → See [defineEmits-no-runtime-and-type-mixed](defineEmits-no-runtime-and-type-mixed.md)
- Native event listeners not responding to clicks → See [native-event-collision-with-emits](native-event-collision-with-emits.md)
- Component event fires twice when clicking → See [undeclared-emits-double-firing](undeclared-emits-double-firing.md)

### Templates
- Getting template compilation errors with statements → See [template-expressions-restrictions](template-expressions-restrictions.md)
- "Cannot read property of undefined" runtime errors → See [v-if-null-check-order](v-if-null-check-order.md)
- Dynamic directive arguments not working properly → See [dynamic-argument-constraints](dynamic-argument-constraints.md)
- v-else elements rendering unconditionally always → See [v-else-must-follow-v-if](v-else-must-follow-v-if.md)
- Mixing v-if with v-for causes precedence bugs and migration breakage → See [no-v-if-with-v-for](no-v-if-with-v-for.md)
- Template function calls mutating state cause unpredictable re-render bugs → See [template-functions-no-side-effects](template-functions-no-side-effects.md)
- Child components in loops showing undefined data → See [v-for-component-props](v-for-component-props.md)
- Array order changing after sorting or reversing → See [v-for-computed-reverse-sort](v-for-computed-reverse-sort.md)
- List items disappearing or swapping state unexpectedly → See [v-for-key-attribute](v-for-key-attribute.md)
- Getting off-by-one errors with range iteration → See [v-for-range-starts-at-one](v-for-range-starts-at-one.md)
- v-show or v-else not working on template elements → See [v-show-template-limitation](v-show-template-limitation.md)

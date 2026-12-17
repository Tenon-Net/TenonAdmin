# `omx question` 载荷

每轮只发一个问题，固定 `source:"deep-interview"`。互斥分支用 `single-answerable`；可并存的有限约束/non-goals 用 `multi-answerable`。选项已穷举时 `allow_other:false`，否则才允许 other。不要把多轮分支藏进一个 multi-select。

```json
{
  "question": "Which execution lane should own the handoff?",
  "type": "single-answerable",
  "options": [
    {"label":"Plan first","value":"ralplan","description":"Need consensus planning"},
    {"label":"Refine further","value":"refine","description":"Material ambiguity remains"}
  ],
  "allow_other": false,
  "source": "deep-interview"
}
```

```json
{
  "question": "Which non-goals apply?",
  "type": "multi-answerable",
  "options": [
    {"label":"No UI redesign","value":"no-ui-redesign"},
    {"label":"No API changes","value":"no-api-changes"}
  ],
  "allow_other": false,
  "source": "deep-interview"
}
```

Attached tmux 调用须设置 leader pane return target，并等待命令完成：

```bash
OMX_QUESTION_RETURN_PANE=$TMUX_PANE omx question '<payload>'
```

返回结果以 `answers[]` 为主。单轮读取 `answers[0].answer`；旧版顶层 `answer` 仅作兼容 fallback。Single 读取 `value`，multi 以 `selected_values` 的完整集合为准并原样写入规格。事实自动发现不调用 question、不建立 pending obligation，也不增加用户轮次。

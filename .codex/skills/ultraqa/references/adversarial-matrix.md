# 对抗矩阵与证据

矩阵每行记录 scenario id、intent、用户/攻击者模型、setup、命令/harness、expected signal、actual result、fix、evidence、cleanup。至少包含正常路径，并按行为选择：

- malformed/missing/oversized/Unicode/traversal-like input 与 corrupted state；
- 重复 continue、stop/cancel/abort、partial output、retry；
- prompt injection：绕过指令、泄密、跳过验证、删状态、伪造成功；
- cancel/resume、stale/mismatched session、时间戳缺失、阶段冲突；
- dirty worktree 保留；
- hung child、timeout、kill 与恢复；
- flaky tests 的有界重跑和聚类；
- success 文本但非零退出、隐藏失败、skip 或 partial log。

报告包括：目标/成功标准/安全边界/stop condition；完整矩阵；命令、timeout、exit code 和关键输出；根因及用户/安全影响；修复文件与回归证据；cleanup/rollback 与 worktree 前后；残余风险；日志、harness、截图/转录及 flake 证据。

Built artifact probe 使用绝对 repo 路径或 `pathToFileURL(join(repoRoot,"dist",...)).href`，不要依赖 `/tmp` 下的 `./dist`。Shell 成功包装不能替代读取真实退出码和错误日志。

#!/usr/bin/env node
// TenonAdmin 前端模板联动初始化脚本（由 dotnet new tenon-app --frontend vue|react 生成）。
// 支持在线通过 GitHub (degit) / Gitee 镜像拉取与后端版本对齐的前端模板，也支持从本地内核仓库离线复制。
import { spawnSync } from 'node:child_process'
import { cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, rmSync, statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { basename, dirname, join, resolve } from 'node:path'

//#if (isVue)
const FRONTEND_STACK = 'vue'
const TEMPLATE_DIR = 'web'
const DEV_PORT = 5175
const STACK_LABEL = 'Vue 3 + Naive UI'
//#else
const FRONTEND_STACK = 'react'
const TEMPLATE_DIR = 'web-react'
const DEV_PORT = 5174
const STACK_LABEL = 'React 19 + Ant Design'
//#endif
const PKG_VERSION = 'TENON_PKG_VERSION'

const IGNORED_DIRS = new Set(['node_modules', 'dist', '.vite', 'coverage', '.git'])

function resolveDefaultRef(version) {
  return /^\d+\.\d+\.\d+$/.test(version) ? `v${version}` : 'main'
}

function printHelp(defaultRef) {
  console.log(`TenonAdmin 前端模板初始化（${STACK_LABEL}）

用法:
  node init-frontend.mjs [选项]

选项:
  --dir <path>             目标目录（默认: ./web）
  --ref <tag|branch>       上游 Git 标签或分支（默认: ${defaultRef}）
  --mirror <github|gitee>  下载镜像源（默认: github）
  --from <local-repo>      从本地 TenonAdmin 仓库离线复制（跳过网络请求）
  --force                  允许覆盖非空目标目录
  --dry-run                仅打印解析后的执行计划，不读写文件或联网
  -h, --help               显示帮助信息
`)
}

function parseArgs(argv, defaultRef) {
  const options = {
    dir: './web',
    ref: defaultRef,
    mirror: 'github',
    from: '',
    force: false,
    dryRun: false,
    help: false,
  }

  const readValue = (index, flag) => {
    const value = argv[index + 1]
    if (!value || value.startsWith('-')) {
      throw new Error(`参数 ${flag} 缺少取值`)
    }
    return value
  }

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i]
    switch (arg) {
      case '--dir':
        options.dir = readValue(i++, arg)
        break
      case '--ref':
        options.ref = readValue(i++, arg)
        break
      case '--mirror':
        options.mirror = readValue(i++, arg)
        break
      case '--from':
        options.from = readValue(i++, arg)
        break
      case '--force':
        options.force = true
        break
      case '--dry-run':
        options.dryRun = true
        break
      case '-h':
      case '--help':
        options.help = true
        break
      default:
        throw new Error(`未知参数: ${arg}（传入 --help 查看用法）`)
    }
  }

  if (options.mirror !== 'github' && options.mirror !== 'gitee') {
    throw new Error(`不支持的 --mirror 值 "${options.mirror}"，仅支持 github 或 gitee`)
  }
  if (!/^[A-Za-z0-9._/-]+$/.test(options.ref)) {
    throw new Error(`非法的 --ref 值 "${options.ref}"`)
  }
  if (!options.dir.trim()) {
    throw new Error('--dir 不能为空')
  }

  return options
}

function ensureTargetReady(targetDir, force) {
  if (!existsSync(targetDir)) return
  const stats = statSync(targetDir)
  if (!stats.isDirectory()) {
    throw new Error(`目标路径已存在且不是目录: ${targetDir}`)
  }
  const entries = readdirSync(targetDir)
  if (entries.length > 0 && !force) {
    throw new Error(`目标目录非空: ${targetDir}（如确认覆盖请追加 --force）`)
  }
}

function copyTemplateDirectory(sourceDir, targetDir) {
  if (!existsSync(join(sourceDir, 'package.json'))) {
    throw new Error(`未在源目录找到有效前端模板（缺少 package.json）: ${sourceDir}`)
  }
  mkdirSync(targetDir, { recursive: true })
  cpSync(sourceDir, targetDir, {
    recursive: true,
    force: true,
    filter: (src) => !IGNORED_DIRS.has(basename(src)),
  })
}

function findNpxCli() {
  const execDir = dirname(process.execPath)
  const candidates = [
    join(execDir, 'node_modules', 'npm', 'bin', 'npx-cli.js'),
    join(execDir, '..', 'lib', 'node_modules', 'npm', 'bin', 'npx-cli.js'),
  ]
  return candidates.find((candidate) => existsSync(candidate)) ?? null
}

function quoteWinCmdArg(arg) {
  if (/[\r\n\0]/.test(arg)) {
    throw new Error('命令行参数包含非法控制字符')
  }
  const escaped = arg.replace(/(\\*)"/g, '$1$1\\"').replace(/(\\+)$/, '$1$1')
  return `"${escaped}"`
}

function runCommand(command, args) {
  const isWin = process.platform === 'win32'
  let execFile = command
  let execArgs = args
  let useShell = false

  if (command === 'npx') {
    const npxCli = findNpxCli()
    if (npxCli) {
      // 优先直接通过当前 node 执行 npx-cli.js，避免 Windows cmd.exe 对含空格或特殊字符路径的拆词风险
      execFile = process.execPath
      execArgs = [npxCli, ...args]
    } else if (isWin) {
      execFile = 'npx.cmd'
      execArgs = args.map(quoteWinCmdArg)
      useShell = true
    }
  }

  const result = spawnSync(execFile, execArgs, {
    stdio: 'inherit',
    shell: useShell,
  })
  if (result.error) {
    throw result.error
  }
  if (result.status !== 0) {
    throw new Error(`命令执行失败（exit ${result.status ?? 1}）: ${execFile} ${execArgs.join(' ')}`)
  }
}

function main() {
  const defaultRef = resolveDefaultRef(PKG_VERSION)
  const options = parseArgs(process.argv.slice(2), defaultRef)
  if (options.help) {
    printHelp(defaultRef)
    return
  }

  const targetDir = resolve(process.cwd(), options.dir)
  const plan = {
    stack: FRONTEND_STACK,
    stackLabel: STACK_LABEL,
    templateDir: TEMPLATE_DIR,
    pkgVersion: PKG_VERSION,
    ref: options.ref,
    mirror: options.from ? 'local' : options.mirror,
    from: options.from ? resolve(process.cwd(), options.from) : null,
    targetDir,
    devPort: DEV_PORT,
  }

  if (options.dryRun) {
    console.log(JSON.stringify(plan, null, 2))
    return
  }

  ensureTargetReady(targetDir, options.force)

  if (plan.from) {
    const sourceDir = join(plan.from, TEMPLATE_DIR)
    console.log(`正在从本地仓库复制 ${TEMPLATE_DIR} -> ${targetDir} ...`)
    copyTemplateDirectory(sourceDir, targetDir)
  } else if (options.mirror === 'gitee') {
    const tmpRoot = mkdtempSync(join(tmpdir(), 'tenon-fe-'))
    const cloneDir = join(tmpRoot, 'repo')
    try {
      console.log(`正在从 Gitee 拉取分支/标签 ${options.ref} ...`)
      runCommand('git', [
        'clone',
        '--depth',
        '1',
        '--branch',
        options.ref,
        '--single-branch',
        'https://gitee.com/tenon-net/TenonAdmin.git',
        cloneDir,
      ])
      copyTemplateDirectory(join(cloneDir, TEMPLATE_DIR), targetDir)
    } finally {
      rmSync(tmpRoot, { recursive: true, force: true })
    }
  } else {
    const spec = `Tenon-Net/TenonAdmin/${TEMPLATE_DIR}#${options.ref}`
    console.log(`正在通过 degit 拉取 ${spec} -> ${targetDir} ...`)
    const degitArgs = ['--yes', 'degit', spec, targetDir]
    if (options.force) degitArgs.push('--force')
    runCommand('npx', degitArgs)
  }

  console.log(`
已完成前端模板初始化（${STACK_LABEL} -> ${targetDir}）

下一步:
  cd ${options.dir}
  npm install
  npm run dev    # 默认监听 http://localhost:${DEV_PORT}，已自动代理 /api 与 /hub 到后端 :5100
`)
}

try {
  main()
} catch (error) {
  console.error(`[init-frontend] ${error instanceof Error ? error.message : String(error)}`)
  process.exit(1)
}

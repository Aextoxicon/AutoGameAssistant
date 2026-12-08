/**
 * aga-elevated —— 把"以管理员权限跑aga plan"注册成DSH工具
 *
 * 提权进程无法继承DSH的stdio句柄，所以结果由PowerShell脚本写文件、本插件读回；
 * MCP的观察类工具保持非提权，不受影响
 */
import { execFile } from 'node:child_process'
import { readFile, rm } from 'node:fs/promises'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { promisify } from 'node:util'

const runFile = promisify(execFile)

export const inject = ['tools']

const pluginDir = fileURLToPath(new URL('.', import.meta.url))
const repo = join(pluginDir, '..', '..')
const script = join(pluginDir, 'elevated-run.ps1')
const buildDir = join(repo, 'build')
const resultFiles = [
  join(buildDir, 'aga-elevated-out.txt'),
  join(buildDir, 'aga-elevated-err.txt'),
  join(buildDir, 'aga-elevated-rc.txt'),
]

const STR = { type: 'string' }

function jsonTool({ name, description, parameters, run }) {
  const required = []
  const properties = {}
  for (const [key, spec] of Object.entries(parameters)) {
    const { required: isRequired, ...rest } = spec ?? {}
    if (isRequired === true) required.push(key)
    properties[key] = rest
  }
  return {
    name,
    description,
    parameters: { type: 'object', properties, required, additionalProperties: false },
    output: {
      schema: STR,
      render: (_args, value) => [{ type: 'text', text: value }],
    },
    async execute(args, exec) {
      const value = await run(args ?? {}, exec)
      return typeof value === 'string' ? value : JSON.stringify(value, null, 2)
    },
  }
}

async function readResults() {
  const [out, err, rc] = await Promise.all(
    resultFiles.map((f) => readFile(f, 'utf8').catch(() => '')),
  )
  return { out, err, rc }
}

export function apply(ctx) {
  ctx.tools.register(
    jsonTool({
      name: 'aga_run_elevated',
      description:
        '以管理员权限运行AutoGameAssistant的页面动作plan。游戏窗口是高完整性级别，普通aga_click会被UIPI拦截，必须用本工具跑plan。' +
        '返回{ok, rc, output, error}。plan传相对仓库根目录的路径（如config/gfl2/daily-full.plan.json）或绝对路径。' +
        '结果由提权runner写文件后读回，不依赖MCP stdio。长时间战斗plan可能跑几分钟，工具调用需相应超时。',
      parameters: {
        plan: { ...STR, description: 'plan文件路径', required: true },
      },
      async run(args) {
        await Promise.all(resultFiles.map((f) => rm(f, { force: true }).catch(() => {})))
        try {
          await runFile('powershell.exe', [
            '-NoProfile',
            '-ExecutionPolicy', 'Bypass',
            '-File', script,
            '-Plan', args.plan,
          ], { maxBuffer: 8 * 1024 * 1024, windowsHide: true })
        } catch (e) {
          const results = await readResults()
          return {
            ok: false,
            rc: results.rc,
            error: String(e?.message ?? e),
            output: results.out,
          }
        }
        const results = await readResults()
        return {
          ok: /^RC=0\b/.test(results.rc.trim()),
          rc: results.rc.trim(),
          output: results.out.trim(),
          error: results.err.trim(),
        }
      },
    }),
  )
}

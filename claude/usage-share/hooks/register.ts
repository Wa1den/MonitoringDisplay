import type { EngineInterface, Register, SessionRateLimit } from 'claude-code'

// Лимиты Claude для панели MonitoringDisplay. Claude Code нигде на диске их не хранит, их отдаёт
// только движок модов, поэтому мод пишет их в файл, а панель его читает. Формат — в README.md
// рядом; меняется только с поднятой версией у обеих сторон.

type Window = { pct: number; resetsAt: number | null } | null

const toWindow = (w: SessionRateLimit | undefined): Window => {
  if (w === undefined) return null
  const at = w.resetsAt === undefined ? Number.NaN : Date.parse(w.resetsAt)

  return { pct: w.percentUsed, resetsAt: Number.isNaN(at) ? null : at }
}

let target: string | undefined
let last = ''      // окна последней записи
let lastWrite = 0  // её время, мс

// В профиле, а не в %LOCALAPPDATA%: Claude Desktop — пакет MSIX, и всё, что его процессы пишут в
// AppData, уходит в частную копию пакета (Packages\Claude_…\LocalCache). Панель снаружи пакета
// такого файла не видит; ~/.claude пакет не подменяет (05.12.2026).
async function usagePath($: EngineInterface): Promise<string | undefined> {
  if (target !== undefined) return target
  const home = (await $.env.get('USERPROFILE')) ?? (await $.env.get('HOME'))
  if (home === undefined || home === '') return undefined
  target = `${home}\\.claude\\usage-share\\usage.json`

  return target
}

async function share($: EngineInterface, windows: readonly SessionRateLimit[]) {
  const fiveHour = toWindow(windows.find(w => w.kind === 'five_hour'))
  const sevenDay = toWindow(windows.find(w => w.kind === 'seven_day'))

  // вне подписки и до первого ответа окон нет: прежний файл лучше пустого
  if (fiveHour === null && sevenDay === null) return

  const path = await usagePath($)
  if (path === undefined) return

  const body: Record<string, unknown> = { version: 1, updatedAt: await $.clock.now() }
  if (fiveHour !== null) body.fiveHour = fiveHour
  if (sevenDay !== null) body.sevenDay = sevenDay

  // одинаковые окна не переписываются, но время записи обновляется не реже раза в 10 минут:
  // по нему панель понимает, что значения живые
  const key = JSON.stringify([fiveHour, sevenDay])
  const stamp = body.updatedAt as number
  if (key === last && stamp - lastWrite < 600000) return

  // временный файл и переименование одним шагом: панель не застанет файл записанным наполовину;
  // у каждой сессии свой временный файл, потому что пишут все открытые сессии
  const temp = `${path}.${Math.random().toString(36).slice(2, 10)}.tmp`
  await $.fs.write(temp, JSON.stringify(body))
  await $.fs.rename(temp, path)

  last = key
  lastWrite = stamp
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    try {
      const { rateLimits } = await $.session.usage()
      await share($, rateLimits)
    } catch {
      // лимиты ещё не пришли: их принесёт первый session.measure
    }

    return next(e)
  })

  // после каждого ответа: при тех же окнах share() пишет только раз в 10 минут
  on('session.measure', async ($, e, next) => {
    await share($, e.rateLimits).catch(() => undefined)

    return next(e)
  })
}

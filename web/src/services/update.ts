// Says when a newer copy of the site has been published, and whether now is a safe moment to reload
import { useEffect, useState, useSyncExternalStore } from 'react'

declare const __BUILD__: string

const EVERY = 5 * 60_000

let holds = 0
const watchers = new Set<() => void>()
const tell = () => watchers.forEach((watch) => watch())
const subscribe = (watch: () => void) => {
  watchers.add(watch)
  return () => { watchers.delete(watch) }
}

/** Call while something would be lost by reloading; call the returned function when it is done. */
export function holdUpdate(): () => void {
  holds++
  tell()
  let held = true
  return () => {
    if (!held) return
    held = false
    holds--
    tell()
  }
}

async function published(): Promise<string | null> {
  try {
    const res = await fetch(`${import.meta.env.BASE_URL}version.json?t=${Date.now()}`, { cache: 'no-store' })
    return res.ok ? String((await res.json()).build || '') || null : null
  } catch {
    return null // offline: ask again later
  }
}

export function useUpdate() {
  const [newer, setNewer] = useState<string | null>(null)
  const [dismissed, setDismissed] = useState<string | null>(null)
  const busy = useSyncExternalStore(subscribe, () => holds > 0)

  useEffect(() => {
    // Only a built site has a version file
    if (!import.meta.env.PROD) return
    let gone = false
    const check = async () => {
      if (document.hidden) return
      const build = await published()
      if (!gone && build) setNewer(build === __BUILD__ ? null : build)
    }
    check()
    const timer = window.setInterval(check, EVERY)
    document.addEventListener('visibilitychange', check)
    window.addEventListener('online', check)
    return () => {
      gone = true
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', check)
      window.removeEventListener('online', check)
    }
  }, [])

  return { ready: newer !== null && newer !== dismissed, busy, later: () => setDismissed(newer) }
}

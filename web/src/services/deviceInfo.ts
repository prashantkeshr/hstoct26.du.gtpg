// What this browser can say about the device, for the PC owner's connection history.
// Nothing that needs a permission prompt, and no fingerprinting tricks.
type Hints = { model?: string; platform?: string; platformVersion?: string; fullVersionList?: { brand: string; version: string }[] }

function browserId(): string {
  let id = localStorage.getItem('dh_browser')
  if (!id) {
    id = [...crypto.getRandomValues(new Uint8Array(8))].map((b) => b.toString(16).padStart(2, '0')).join('')
    localStorage.setItem('dh_browser', id)
  }
  return id
}

export async function deviceInfo(): Promise<Record<string, string>> {
  const nav = navigator as Navigator & {
    userAgentData?: { getHighEntropyValues: (hints: string[]) => Promise<Hints> }
    deviceMemory?: number
    connection?: { effectiveType?: string; type?: string }
  }
  const hints: Hints = await nav.userAgentData?.getHighEntropyValues(['model', 'platformVersion', 'fullVersionList']).catch(() => ({})) ?? {}
  const info: Record<string, string | number | undefined> = {
    browserId: browserId(),
    model: hints.model,
    platform: hints.platform ?? nav.platform,
    platformVersion: hints.platformVersion,
    browserVersion: hints.fullVersionList?.filter((b) => !/not.?a.?brand/i.test(b.brand)).map((b) => `${b.brand} ${b.version}`).join(', '),
    screen: `${screen.width}x${screen.height}`,
    window: `${innerWidth}x${innerHeight}`,
    pixelRatio: devicePixelRatio,
    touch: nav.maxTouchPoints,
    cores: nav.hardwareConcurrency,
    memory: nav.deviceMemory && `about ${nav.deviceMemory} GB`,
    language: nav.languages.join(', '),
    timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    localTime: new Date().toString(),
    network: nav.connection && [nav.connection.type, nav.connection.effectiveType].filter(Boolean).join(' '),
    app: matchMedia('(display-mode: standalone)').matches ? 'Installed app' : 'Browser tab',
  }
  return Object.fromEntries(Object.entries(info).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)]))
}

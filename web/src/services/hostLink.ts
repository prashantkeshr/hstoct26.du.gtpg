const HOST = /^https:\/\/[a-z0-9-]+(\.[a-z0-9-]+)?\.trycloudflare\.com\/?$/i

// Accepts the desktop app's QR text (…/#host=<link>) or a bare tunnel link
export function parseHostLink(text: string): string | null {
  const hash = text.indexOf('#')
  const link = hash >= 0 ? new URLSearchParams(text.slice(hash + 1)).get('host') : text.trim()
  return link && HOST.test(link) ? link : null
}

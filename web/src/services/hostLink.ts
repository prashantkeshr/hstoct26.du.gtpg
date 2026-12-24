// Temporary Cloudflare links, or a permanent address on dhurta.com. Nothing else, so a
// scanned code cannot send your password to a stranger's server.
const HOST = /^https:\/\/([a-z0-9-]+(\.[a-z0-9-]+)?\.trycloudflare\.com|[a-z0-9-]+\.dhurta\.com)\/?$/i

// Accepts the desktop app's QR text (…/#host=<link>) or a bare tunnel link
export function parseHostLink(text: string): string | null {
  const hash = text.indexOf('#')
  const link = hash >= 0 ? new URLSearchParams(text.slice(hash + 1)).get('host') : text.trim()
  return link && HOST.test(link) ? link : null
}

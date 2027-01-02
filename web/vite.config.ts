import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { copyFileSync, readFileSync, writeFileSync } from 'node:fs'
import { createHash } from 'node:crypto'

// Each icon's address carries a fingerprint of the picture, so browsers fetch it again when it changes
const ICONS = /\/(favicon[\w-]*\.(?:ico|png)|apple-touch-icon\.png|manifest\.webmanifest|brand\/[\w-]+\.png)(?=")/g
const fingerprint = (folder: string, file: string): string => {
  const content = file === 'manifest.webmanifest'
    ? stamp(readFileSync(`${folder}/${file}`, 'utf8'), folder)
    : readFileSync(`${folder}/${file}`)
  return createHash('sha256').update(content).digest('hex').slice(0, 8)
}
const stamp = (text: string, folder: string): string => text.replace(ICONS, (address, file) =>
  `${address}?v=${fingerprint(folder, file)}`)

const iconVersions = {
  name: 'icon-versions',
  apply: 'build' as const,
  transformIndexHtml: (html: string) => stamp(html, 'public'),
  // The manifest is stamped first: its own address then changes whenever an icon inside it does
  writeBundle: () => writeFileSync('dist/manifest.webmanifest', stamp(readFileSync('dist/manifest.webmanifest', 'utf8'), 'public')),
}

// Each build is numbered, so an open page can tell that a newer one has been published
const BUILD = Date.now().toString(36)
const buildNumber = {
  name: 'build-number',
  apply: 'build' as const,
  writeBundle: () => writeFileSync('dist/version.json', JSON.stringify({ build: BUILD })),
}

// GitHub Pages serves files only: public pages get their own copy of the app, any other address gets 404.html
const appFallback = {
  name: 'spa-fallback',
  apply: 'build' as const,
  closeBundle: () => ['404', 'auth', 'help', 'download', 'donate'].forEach((page) => copyFileSync('dist/index.html', `dist/${page}.html`)),
}

// Only this site's own scripts may run, and it may only talk to Dhurta Host addresses
const POLICY = [
  "default-src 'self'",
  "script-src 'self'",
  "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com",
  "font-src 'self' https://fonts.gstatic.com",
  "img-src 'self' data: blob:",
  "media-src 'self' blob:",
  "worker-src 'self' blob:",
  "connect-src 'self' https://*.trycloudflare.com wss://*.trycloudflare.com https://*.dhurta.com wss://*.dhurta.com https://ntfy.sh"
    + ' http://localhost:* ws://localhost:* http://127.0.0.1:* ws://127.0.0.1:*',
  "object-src 'none'",
  "base-uri 'self'",
  "form-action 'self'",
].join('; ')

const securityPolicy = {
  name: 'content-security-policy',
  apply: 'build' as const,
  transformIndexHtml: () => [{ tag: 'meta', attrs: { 'http-equiv': 'Content-Security-Policy', content: POLICY }, injectTo: 'head-prepend' as const }],
}

export default defineConfig({
  plugins: [react(), securityPolicy, iconVersions, buildNumber, appFallback],
  define: { __BUILD__: JSON.stringify(BUILD) },
  base: process.env.VITE_BASE_PATH ?? '/',
  build: {
    outDir: 'dist',
    sourcemap: false,
  },
  server: {
    proxy: {
      '/api': {
        target: 'http://127.0.0.1:8765',
        changeOrigin: true,
      },
      '/ws': {
        target: 'ws://127.0.0.1:8765',
        ws: true,
        changeOrigin: true,
      },
    },
  },
})

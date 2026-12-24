import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { copyFileSync } from 'node:fs'

// GitHub Pages serves 404.html for addresses like /auth, so make it a copy of the app
const appFallback = {
  name: 'spa-fallback',
  apply: 'build' as const,
  closeBundle: () => copyFileSync('dist/index.html', 'dist/404.html'),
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
  "connect-src 'self' https://*.trycloudflare.com wss://*.trycloudflare.com https://*.dhurta.com wss://*.dhurta.com"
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
  plugins: [react(), securityPolicy, appFallback],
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

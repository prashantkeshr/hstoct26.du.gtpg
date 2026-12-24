import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import { setEndpoint, clearTokens } from './services/auth'
import App from './App.tsx'

// A scanned QR code carries the host link as #host=…; it only pre-fills the field
const scanned = new URLSearchParams(window.location.hash.slice(1)).get('host')
if (scanned && /^https:\/\/[a-z0-9-]+\.trycloudflare\.com\/?$/i.test(scanned)) {
  clearTokens()
  setEndpoint(scanned)
  window.history.replaceState(null, '', `${import.meta.env.BASE_URL}auth`)
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)

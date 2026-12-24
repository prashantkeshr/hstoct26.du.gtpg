import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import { setEndpoint, clearTokens } from './services/auth'
import { parseHostLink } from './services/hostLink'
import App from './App.tsx'

// A scanned QR code carries the host link as #host=…; it only pre-fills the field
const scanned = parseHostLink(window.location.hash)
if (scanned) {
  clearTokens()
  setEndpoint(scanned)
  window.history.replaceState(null, '', `${import.meta.env.BASE_URL}auth`)
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)

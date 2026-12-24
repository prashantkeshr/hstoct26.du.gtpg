import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import { setEndpoint, clearTokens } from './services/auth'
import { parseHostLink } from './services/hostLink'
import { rememberKey } from './services/secure'
import App from './App.tsx'

// A scanned QR code carries the host link as #host=…; it only pre-fills the field
const scanned = parseHostLink(window.location.hash)
if (scanned) {
  clearTokens()
  rememberKey(window.location.hash)
  setEndpoint(scanned)
  window.history.replaceState(null, '', `${import.meta.env.BASE_URL}auth`)
}

// Another site must not be able to show this one inside a hidden frame and steal clicks
if (window.top !== window.self) throw new Error('Dhurta Host does not run inside another page.')

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)

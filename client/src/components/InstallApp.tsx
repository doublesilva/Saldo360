import { useEffect, useState } from 'react'

interface InstallPrompt extends Event {
  prompt(): Promise<{ outcome: 'accepted' | 'dismissed' }>
}

export function InstallApp() {
  const [install, setInstall] = useState<InstallPrompt | null>(null)
  useEffect(() => {
    const ready = (event: Event) => {
      if (!('prompt' in event) || typeof event.prompt !== 'function') return
      event.preventDefault()
      setInstall(event as InstallPrompt)
    }
    const installed = () => setInstall(null)
    window.addEventListener('beforeinstallprompt', ready)
    window.addEventListener('appinstalled', installed)
    return () => {
      window.removeEventListener('beforeinstallprompt', ready)
      window.removeEventListener('appinstalled', installed)
    }
  }, [])

  if (!install) return null
  return <button type="button" onClick={() => {
    setInstall(null)
    void install.prompt().catch(() => {})
  }}>Instalar Saldo360</button>
}

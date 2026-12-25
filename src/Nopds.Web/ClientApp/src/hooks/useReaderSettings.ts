import { useCallback, useEffect, useState } from 'react'
import { loadSettings, saveSettings, type ReaderSettings, type ShownTheme } from '../lib/readerSettings'

const appTheme = (): ShownTheme => (document.documentElement.classList.contains('dark') ? 'dark' : 'light')

/** The reader's settings and the theme they come to, which may follow the app's. */
export function useReaderSettings() {
  const [settings, setSettings] = useState(() => loadSettings())
  const [app, setApp] = useState(appTheme)
  useEffect(() => {
    const observer = new MutationObserver(() => setApp(appTheme()))
    observer.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] })
    return () => observer.disconnect()
  }, [])
  const change = useCallback((next: ReaderSettings) => {
    saveSettings(next)
    setSettings(next)
  }, [])
  return { settings, change, theme: settings.theme === 'app' ? app : settings.theme }
}

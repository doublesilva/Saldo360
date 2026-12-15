import { useCallback, useSyncExternalStore } from 'react'

/** Acompanha uma media query; sem suporte a `matchMedia` (testes) vale o layout de desktop. */
export function useMediaQuery(query: string): boolean {
  const subscribe = useCallback((change: () => void) => {
    const media = window.matchMedia?.(query)
    media?.addEventListener('change', change)
    return () => media?.removeEventListener('change', change)
  }, [query])
  return useSyncExternalStore(subscribe, () => window.matchMedia?.(query).matches ?? false)
}

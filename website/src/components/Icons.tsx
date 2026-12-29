export const Logo = ({ size = 32 }: { size?: number }) => (
  <svg viewBox="0 0 256 256" width={size} height={size} aria-hidden="true">
    <rect width="256" height="256" rx="56" fill="#0E0E11" />
    <path d="M68 58V198M68 128L138 86M68 128L138 170" stroke="#fff" strokeWidth="28" strokeLinecap="round" fill="none" />
    <circle cx="190" cy="58" r="17" fill="#fff" /><circle cx="190" cy="198" r="17" fill="#fff" />
  </svg>
)

export const PlayIcon = () => (
  <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><path d="M7 4.5v15a1 1 0 0 0 1.5.86l12-7.5a1 1 0 0 0 0-1.72l-12-7.5A1 1 0 0 0 7 4.5Z" fill="currentColor" /></svg>
)

export const StopIcon = () => (
  <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><rect x="5" y="5" width="14" height="14" rx="2" fill="currentColor" /></svg>
)

export const GlobeIcon = () => (
  <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><path d="M3 12h18M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18Zm0 0c5 5 5 13 0 18-5-5-5-13 0-18Z" fill="none" stroke="currentColor" strokeWidth="1.7" /></svg>
)

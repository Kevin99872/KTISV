import { useEffect, useId, useRef, useState } from 'react'
import type { CSSProperties } from 'react'
import { PlayIcon, StopIcon } from './Icons'

type Clip = { file: string; label: string }

/**
 * 一顆播放泡泡,按下去分裂成各個功能版本。切換版本時保留播放位置,方便直接比較。
 * 音檔全是 tools/make-demo-audio.py 生成的,網頁不會要求麥克風。
 */
export function Listen({ title, note, stop, clips }: { title: string; note: string; stop: string; clips: Clip[] }) {
  const id = useId()
  const audio = useRef<HTMLAudioElement | null>(null)
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState<string | null>(null)
  const [progress, setProgress] = useState(0)

  useEffect(() => {
    // 同一頁有好幾組,開一組就停掉其他組
    const hush = (e: Event) => {
      if ((e as CustomEvent).detail === id) return
      audio.current?.pause()
      setActive(null)
    }
    addEventListener('ktisv-listen', hush)
    return () => { removeEventListener('ktisv-listen', hush); audio.current?.pause() }
  }, [id])

  const press = (file: string) => {
    setOpen(true)
    const player = (audio.current ??= new Audio())
    if (active === file) {
      player.pause()
      setActive(null)
      return
    }
    const at = active ? player.currentTime : 0
    player.src = `${import.meta.env.BASE_URL}audio/${file}.mp3`
    player.loop = true
    player.onloadedmetadata = () => { player.currentTime = at % player.duration }
    player.ontimeupdate = () => setProgress(player.currentTime / (player.duration || 1))
    player.play().catch(() => setActive(null))
    setActive(file)
    dispatchEvent(new CustomEvent('ktisv-listen', { detail: id }))
  }

  return (
    <div className="listen" data-open={open || undefined} style={{ '--n': clips.length } as CSSProperties}>
      <h3>{title}</h3>
      <div className="bubbles">
        <svg className="goo-def" aria-hidden="true">
          <filter id={`${id}goo`}>
            <feGaussianBlur in="SourceGraphic" stdDeviation="8" />
            <feColorMatrix values="1 0 0 0 0  0 1 0 0 0  0 0 1 0 0  0 0 0 20 -9" />
          </filter>
        </svg>
        <div className="goo" aria-hidden="true" style={{ filter: `url(#${id}goo)` }}>
          {clips.map((clip, i) => <span key={clip.file} data-on={active === clip.file || undefined} style={{ '--i': i } as CSSProperties} />)}
        </div>
        {clips.map((clip, i) => (
          <button
            type="button" key={clip.file} className="bubble" style={{ '--i': i, '--p': progress } as CSSProperties}
            data-on={active === clip.file || undefined} aria-pressed={active === clip.file}
            aria-label={active === clip.file ? `${stop} ${clip.label}` : clip.label}
            disabled={!open && i > 0} onClick={() => press(clip.file)}
          >
            {active === clip.file ? <StopIcon /> : <PlayIcon />}
            <span>{clip.label}</span>
          </button>
        ))}
      </div>
      <p className="fine">{note}</p>
    </div>
  )
}

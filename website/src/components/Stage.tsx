import { useEffect, useRef, useState } from 'react'
import type { Demo, DemoState, Levels } from '../audio/demo'
import { useContent } from '../content'
import { PlayIcon, StopIcon } from './Icons'

// 圖形就是 KTISV 的標誌放大三倍:直柱是唯一的混音,兩條斜臂各通向一個出口。
type Point = [number, number]
const CENTRE: Point = [190, 300]
const ENDS = { top: [190, 90], bottom: [190, 510], phones: [400, 174], discord: [400, 426] } satisfies Record<string, Point>
const DOTS = { phones: [556, 90], discord: [556, 510] } satisfies Record<string, Point>
type Output = keyof typeof DOTS

const STRANDS = [
  { id: 'music', from: 'top', lane: -20, freq: 0.052, speed: 3.1 },
  { id: 'vocal', from: 'top', lane: 0, freq: 0.083, speed: 4.3 },
  { id: 'mic', from: 'bottom', lane: 20, freq: 0.071, speed: 3.7 },
] as const
const OUTPUTS: Output[] = ['phones', 'discord']

const smooth = (x: number) => { const t = Math.min(1, Math.max(0, x)); return t * t * (3 - 2 * t) }

/** 一段線(直柱半邊或一條斜臂)上的波形。靠近分岔點時全部收成一股 —— 那裡就是「同一份混音」。 */
function wave(end: Point, lane: number, freq: number, speed: number, level: number, time: number, inward: boolean) {
  const dx = end[0] - CENTRE[0]
  const dy = end[1] - CENTRE[1]
  const length = Math.hypot(dx, dy)
  const [ux, uy] = [dx / length, dy / length]
  let d = ''
  for (let s = 0; s <= length; s += 5) {
    const spread = smooth(s / 90)
    const tail = smooth((length + 24 - s) / 40)
    const phase = freq * s + (inward ? speed : -speed) * time
    const offset = spread * (lane + tail * (3 + 11 * level) * Math.sin(phase) * (0.75 + 0.25 * Math.sin(phase * 0.37)))
    d += `${d ? 'L' : 'M'}${(CENTRE[0] + ux * s - uy * offset).toFixed(1)} ${(CENTRE[1] + uy * s + ux * offset).toFixed(1)}`
  }
  return d
}

const REST: Levels = { music: 0.5, vocal: 0.55, mic: 0.6 }

export function Stage() {
  const t = useContent().stage
  const [state, setState] = useState<DemoState>({ strip: true, monitor: true, echo: false, output: 'discord' })
  const [status, setStatus] = useState<'idle' | 'loading' | 'playing' | 'error'>('idle')
  const demo = useRef<Demo | null>(null)
  const latest = useRef(state)
  const svg = useRef<SVGSVGElement>(null)

  useEffect(() => { latest.current = state; demo.current?.update(state) }, [state])
  useEffect(() => () => demo.current?.stop(), [])

  useEffect(() => {
    const node = svg.current!
    const calm = matchMedia('(prefers-reduced-motion: reduce)')
    const paths = [...node.querySelectorAll<SVGPathElement>('[data-strand]')]
    const levels = { ...REST }
    let frame = 0
    const draw = (now: number) => {
      const target = demo.current?.levels() ?? REST
      for (const { id } of STRANDS) levels[id] += (target[id] - levels[id]) * 0.18
      for (const path of paths) {
        const strand = STRANDS.find((s) => s.id === path.dataset.strand)!
        const end = path.dataset.end as keyof typeof ENDS
        path.setAttribute('d', wave(ENDS[end], strand.lane, strand.freq, strand.speed, levels[strand.id], now / 1000, end === strand.from))
      }
      node.style.setProperty('--level', String(Math.max(levels.music, levels.mic)))
      frame = requestAnimationFrame(draw)
    }
    // 捲出畫面或使用者要求減少動態時就不畫
    let visible = false
    const sync = () => {
      cancelAnimationFrame(frame)
      if (visible && !calm.matches) frame = requestAnimationFrame(draw)
    }
    const watcher = new IntersectionObserver(([entry]) => { visible = entry.isIntersecting; sync() })
    watcher.observe(node)
    calm.addEventListener('change', sync)
    return () => { cancelAnimationFrame(frame); watcher.disconnect(); calm.removeEventListener('change', sync) }
  }, [])

  const toggle = async () => {
    if (status === 'loading') return
    if (demo.current) {
      demo.current.stop()
      demo.current = null
      setStatus('idle')
      return
    }
    setStatus('loading')
    try {
      const { startDemo } = await import('../audio/demo')
      demo.current = await startDemo(latest.current)
      demo.current.update(latest.current)
      setStatus('playing')
    } catch {
      setStatus('error')
    }
  }

  const audible = (id: string, end: string) =>
    (id === 'vocal' && state.strip && end !== 'top') || (id === 'mic' && end === 'phones' && !state.monitor) ? 'off' : undefined

  const caption = status === 'error' ? t.error
    : status === 'idle' || status === 'loading' ? t.states.idle
    : `${state.output === 'discord' ? t.states.discord : state.monitor ? t.states.phones : t.states.phonesNoMonitor} ${state.strip ? t.states.strip : t.states.full}`

  const check = (key: 'strip' | 'monitor' | 'echo') => (
    <label className="check">
      <input type="checkbox" id={`demo-${key}`} checked={state[key]} onChange={(e) => setState({ ...state, [key]: e.target.checked })} />
      <span>{t[key]}</span>
    </label>
  )

  return (
    <section className="stage" aria-label={t.label}>
      <div className="figure">
        <svg ref={svg} viewBox="60 0 600 640" className={status === 'playing' ? 'live' : undefined} aria-hidden="true">
          <path className="k" d="M190 90V510M190 300L400 174M190 300L400 426" />
          {STRANDS.map(({ id, from, lane, freq, speed }) => [from, ...OUTPUTS].map((end) => (
            <path key={id + end} className={`strand ${id}`} data-strand={id} data-end={end} data-off={audible(id, end)}
              d={wave(ENDS[end], lane, freq, speed, REST[id], 0, end === from)} />
          )))}
          <text x="190" y="32" textAnchor="middle">{t.music}</text>
          <text x="190" y="586" textAnchor="middle">{t.mic}</text>
          {OUTPUTS.map((id) => (
            <g key={id} className={`dot ${id}`} data-on={state.output === id || undefined}>
              <circle className="pulse" cx={DOTS[id][0]} cy={DOTS[id][1]} r="51" />
              <circle className="disc" cx={DOTS[id][0]} cy={DOTS[id][1]} r="51" />
              <g transform={`translate(${DOTS[id][0] - 27} ${DOTS[id][1] - 27}) scale(2.25)`} className="glyph">
                {id === 'phones'
                  ? <path d="M4 14v-2a8 8 0 0 1 16 0v2M4 14h3v6H5a1 1 0 0 1-1-1zM20 14h-3v6h2a1 1 0 0 0 1-1z" />
                  : <path d="M4 5h16v11h-9l-4 4v-4H4zM8 10.5h.01M12 10.5h.01M16 10.5h.01" />}
              </g>
              <text x={DOTS[id][0]} y={DOTS[id][1] + 82} textAnchor="middle">{t[id]}</text>
              {state.output === id && <text className="small" x={DOTS[id][0]} y={DOTS[id][1] + 108} textAnchor="middle">{t.listening}</text>}
            </g>
          ))}
        </svg>
        <div role="radiogroup" aria-label={t.where}>
          {OUTPUTS.map((id) => (
            <label key={id} className={`hit ${id}`}>
              <input type="radio" name="demo-output" id={`demo-${id}`} checked={state.output === id} onChange={() => setState({ ...state, output: id })} />
              <span className="sr">{t[id]}</span>
            </label>
          ))}
        </div>
      </div>
      <div className="desk">
        <button type="button" className={status === 'playing' ? 'button play on' : 'button play'} onClick={toggle} aria-busy={status === 'loading'}>
          {status === 'playing' ? <StopIcon /> : <PlayIcon />}
          {status === 'playing' ? t.stop : status === 'loading' ? t.loading : t.play}
        </button>
        {check('strip')}{check('monitor')}{check('echo')}
        <p className="caption" role="status">{caption}</p>
        <p className="fine">{t.note}</p>
      </div>
    </section>
  )
}

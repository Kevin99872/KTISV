import { useEffect, useRef, useState } from 'react'
import { useContent } from '../content'
import data from '../content/videos.json'
import { HTML_LANG, useRoute } from '../site'
import { PlayIcon } from './Icons'

type VideoInfo = { id: string; width: number; height: number; duration: number; chapters: { t: number; zh: string; en: string }[] }
export const videos = Object.fromEntries((data as VideoInfo[]).map((v) => [v.id, v]))

export const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(Math.floor(seconds % 60)).padStart(2, '0')}`

export function Video({ id, title }: { id: string; title: string }) {
  const t = useContent().video
  const { lang, asset } = useRoute()
  const info = videos[id]
  const player = useRef<HTMLVideoElement>(null)
  const [time, setTime] = useState(0)
  const [started, setStarted] = useState(false)
  const file = asset(`media/${id}.${lang}`)
  const current = info.chapters.findLastIndex((c) => c.t <= time + 0.05)

  // 字幕是影片唯一的說明,預設打開。React 不會把 default 屬性帶進已建立的字幕軌
  useEffect(() => {
    const track = player.current?.textTracks[0]
    if (track) track.mode = 'showing'
  }, [])

  // 同一頁有好幾支影片,播這支就暫停別支
  const start = () => {
    setStarted(true)
    for (const other of document.querySelectorAll('video')) if (other !== player.current) other.pause()
  }
  const play = () => player.current?.play().catch(() => {})
  const jump = (t: number) => {
    const video = player.current!
    const seek = () => { video.currentTime = t; play() }
    setTime(t)
    if (video.readyState >= 1) seek()
    else {
      video.addEventListener('loadedmetadata', seek, { once: true })
      video.load()
    }
  }

  return (
    <div className="video">
      <div className="screen" style={{ aspectRatio: `${info.width} / ${info.height}` }}>
        <video ref={player} controls playsInline preload="none" aria-label={title}
          width={info.width} height={info.height} poster={`${file}.webp`}
          onPlay={start} onTimeUpdate={(e) => setTime(e.currentTarget.currentTime)}>
          <source src={`${file}.mp4`} type="video/mp4" />
          <track kind="captions" src={`${file}.vtt`} srcLang={HTML_LANG[lang]} label={t.subtitles} default />
          {t.fallback}
        </video>
        {!started && (
          <button type="button" className="big-play" onClick={play} aria-label={`${t.play}: ${title}`}>
            <PlayIcon /><span>{clock(info.duration)}</span>
          </button>
        )}
      </div>
      <ol className="chapters" aria-label={t.chapters}>
        {info.chapters.map((chapter, i) => (
          <li key={chapter.t}>
            <button type="button" onClick={() => jump(chapter.t)} aria-current={started && i === current ? 'step' : undefined}>
              <span className="time">{clock(chapter.t)}</span>{chapter[lang]}
            </button>
          </li>
        ))}
      </ol>
    </div>
  )
}

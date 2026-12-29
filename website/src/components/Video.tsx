import { useEffect, useRef, useState } from 'react'
import { useContent } from '../content'
import data from '../content/videos.json'
import { HTML_LANG, useRoute, type Lang } from '../site'
import { PlayIcon } from './Icons'

type VideoInfo = { id: string; width: number; height: number; duration: number; chapters: ({ t: number } & Record<Lang, string>)[] }
export const videos = Object.fromEntries((data as VideoInfo[]).map((v) => [v.id, v]))

export const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(Math.floor(seconds % 60)).padStart(2, '0')}`

export function Video({ id, title }: { id: string; title: string }) {
  const t = useContent().video
  const { lang, asset } = useRoute()
  const info = videos[id]
  const player = useRef<HTMLVideoElement>(null)
  const [time, setTime] = useState(0)
  const [started, setStarted] = useState(false)
  const [cue, setCue] = useState('')
  const file = asset(`media/${id}.${lang}`)
  const current = info.chapters.findLastIndex((c) => c.t <= time + 0.05)

  // 字幕疊在畫面上會蓋住正在操作的按鈕,所以平常顯示在影片下方;
  // 全螢幕時看不到下方,才交給瀏覽器疊在畫面上(iOS 的全螢幕走 webkit 事件)
  useEffect(() => {
    const video = player.current!
    const track = video.textTracks[0]
    if (!track) return
    const place = (full: boolean) => { track.mode = full ? 'showing' : 'hidden' }
    const onFull = () => place(document.fullscreenElement === video)
    const enter = () => place(true)
    const leave = () => place(false)
    place(false)
    document.addEventListener('fullscreenchange', onFull)
    video.addEventListener('webkitbeginfullscreen', enter)
    video.addEventListener('webkitendfullscreen', leave)
    return () => {
      document.removeEventListener('fullscreenchange', onFull)
      video.removeEventListener('webkitbeginfullscreen', enter)
      video.removeEventListener('webkitendfullscreen', leave)
    }
  }, [])

  // 直接用時間查當下那句。跳到兩句的交界時,cuechange 事件不一定會再觸發
  const tick = () => {
    const video = player.current!
    const now = video.currentTime + 0.05
    const cues = [...(video.textTracks[0]?.cues ?? [])] as VTTCue[]
    setTime(video.currentTime)
    setCue(cues.findLast((c) => c.startTime <= now && now < c.endTime + 0.05)?.text ?? '')
  }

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
      <div>
        <div className="screen" style={{ aspectRatio: `${info.width} / ${info.height}` }}>
          <video ref={player} controls playsInline preload="none" aria-label={title}
            width={info.width} height={info.height} poster={`${file}.webp`}
            onPlay={start} onTimeUpdate={tick}>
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
        <p className="cue">{started ? cue : t.hint}</p>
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

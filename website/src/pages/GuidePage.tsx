import { Listen } from '../components/Listen'
import { Video } from '../components/Video'
import { useContent } from '../content'

const ORDER = ['setup', 'song', 'vocal', 'discord', 'eq', 'latency'] as const

export function GuidePage() {
  const t = useContent().guide
  const { listen } = t
  const sets: Partial<Record<(typeof ORDER)[number], { file: string; label: string }[]>> = { vocal: listen.song, eq: listen.voice }
  return (
    <>
      <div className="band violet page-head">
        <h1>{t.title}</h1>
        <p className="lead">{t.lead}</p>
        <nav className="toc" aria-label={t.toc}>
          {ORDER.map((id) => <a key={id} href={`#${id}`}>{t.lessons[id].title}</a>)}
          <a href="#faq">{t.faqLink}</a>
        </nav>
      </div>
      {ORDER.map((id) => {
        const lesson = t.lessons[id]
        return (
          <section className="band lesson" id={id} key={id} aria-labelledby={`${id}-title`}>
            <div className="intro"><h2 id={`${id}-title`}>{lesson.title}</h2><p>{lesson.text}</p></div>
            <Video id={id} title={lesson.title} />
            {sets[id] && <Listen title={listen.title} note={listen.note} stop={listen.stop} clips={sets[id]} />}
            <div className="notes">
              <ol className="steps">{lesson.steps.map((step) => <li key={step}>{step}</li>)}</ol>
              <p className="tip"><strong>{t.tipLabel}</strong>{lesson.tip}</p>
            </div>
          </section>
        )
      })}
      <section className="band ink" id="faq" aria-labelledby="faq-title">
        <div className="intro"><h2 id="faq-title">{t.faqTitle}</h2></div>
        <div className="faq">
          {t.faq.map((item) => <details key={item.q}><summary>{item.q}</summary><p>{item.a}</p></details>)}
        </div>
        <p>{t.help}</p>
      </section>
    </>
  )
}

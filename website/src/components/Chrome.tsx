import { useContent } from '../content'
import { HTML_LANG, LANG_NAME, LANGS, REPO, useRoute, type PageId } from '../site'
import { GlobeIcon, Logo } from './Icons'

export function Header() {
  const t = useContent()
  const { page, lang, to } = useRoute()
  const link = (id: PageId) => (
    <a href={to(id)} aria-current={page === id ? 'page' : undefined} className={id === 'home' ? 'wide' : undefined}>{t.nav[id]}</a>
  )
  return (
    <header className="top">
      <a className="brand" href={to('home')} aria-label="KTISV"><Logo /><span>KTISV</span></a>
      <nav aria-label={t.nav.label}>
        {link('home')}{link('guide')}{link('download')}
        <a className="wide" href={REPO}>{t.nav.source}</a>
        <details className="langs">
          <summary><GlobeIcon /><span className="sr">{t.nav.langLabel}: </span><span className="langs-now">{LANG_NAME[lang]}</span></summary>
          <ul>
            {LANGS.map((l) => (
              <li key={l}><a href={to(page, '', l)} lang={HTML_LANG[l]} hrefLang={HTML_LANG[l]} aria-current={l === lang ? 'true' : undefined}>{LANG_NAME[l]}</a></li>
            ))}
          </ul>
        </details>
      </nav>
    </header>
  )
}

export function Footer() {
  const t = useContent()
  const { to } = useRoute()
  return (
    <footer className="band foot">
      <div className="foot-brand"><Logo size={56} /><p>{t.footer.text}</p></div>
      <nav aria-label={t.footer.links}>
        <a href={to('home')}>{t.nav.home}</a>
        <a href={to('guide')}>{t.nav.guide}</a>
        <a href={to('download')}>{t.nav.download}</a>
        <a href={REPO}>{t.nav.source}</a>
      </nav>
      <p className="fine">{t.footer.license}<br />{t.footer.disclaimer}</p>
    </footer>
  )
}

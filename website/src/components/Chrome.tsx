import { useContent } from '../content'
import { REPO, useRoute, type PageId } from '../site'
import { Logo } from './Icons'

export function Header() {
  const t = useContent()
  const { page, lang, to } = useRoute()
  const link = (id: PageId) => (
    <a href={to(id)} aria-current={page === id ? 'page' : undefined} className={id === 'home' ? 'wide' : undefined}>{t.nav[id]}</a>
  )
  const other = lang === 'zh' ? 'en' : 'zh'
  return (
    <header className="top">
      <a className="brand" href={to('home')} aria-label="KTISV"><Logo /><span>KTISV</span></a>
      <nav aria-label={t.nav.label}>
        {link('home')}{link('guide')}{link('download')}
        <a className="wide" href={REPO}>{t.nav.source}</a>
        <a href={to(page, '', other)} lang={other === 'zh' ? 'zh-Hant-TW' : 'en'} hrefLang={other === 'zh' ? 'zh-Hant-TW' : 'en'}>{t.nav.langLabel}</a>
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

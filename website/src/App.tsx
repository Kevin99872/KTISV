import { Footer, Header } from './components/Chrome'
import { content } from './content'
import { DownloadPage } from './pages/DownloadPage'
import { GuidePage } from './pages/GuidePage'
import { HomePage } from './pages/HomePage'
import { RouteContext, type Route } from './site'

const pages = { home: HomePage, guide: GuidePage, download: DownloadPage }

export function App({ route }: { route: Route }) {
  const Page = pages[route.page]
  return (
    <RouteContext value={route}>
      <a className="skip" href="#main">{content[route.lang].nav.skip}</a>
      <Header />
      <main id="main"><Page /></main>
      <Footer />
    </RouteContext>
  )
}

import { Phrases } from '../components/Phrases'
import { Stage } from '../components/Stage'
import { Video } from '../components/Video'
import { useContent } from '../content'
import { fileUrl, useRoute } from '../site'

const SCALE = 60

export function HomePage() {
  const t = useContent()
  const { lang, to, asset } = useRoute()
  const { hero, tour, renewed, separation, tune, latency, limits, open } = t
  return (
    <>
      <div className="band hero">
        <div className="pitch">
          <h1><Phrases parts={hero.title} /></h1>
          <p className="lead">{hero.lead}</p>
          <div className="actions">
            <a className="button solid" href={fileUrl('setup')}>{hero.primary}</a>
            <a className="button line" href={to('guide')}>{hero.secondary}</a>
          </div>
          <p className="fine">{hero.fine}</p>
        </div>
        <Stage />
      </div>

      <section className="band" aria-labelledby="tour">
        <div className="intro"><h2 id="tour">{tour.title}</h2><p>{tour.text}</p></div>
        <Video id="overview" title={tour.title} />
        <p className="after"><a href={to('guide')}>{tour.more}</a></p>
      </section>

      <section className="band" aria-labelledby="renewed">
        <div className="intro"><h2 id="renewed">{renewed.title}</h2><p>{renewed.text}</p></div>
        <Video id="whatsnew" title={renewed.title} />
      </section>

      <section className="band ink" aria-labelledby="separation">
        <div className="intro"><h2 id="separation">{separation.title}</h2><p>{separation.text}</p></div>
        <table className="compare">
          <thead><tr>{separation.cols.map((c, i) => i ? <th key={c} scope="col">{c}</th> : <td key="corner" />)}</tr></thead>
          <tbody>
            {separation.rows.map(([name, ...cells]) => (
              <tr key={name}>
                <th scope="row">{name}</th>
                {cells.map((cell, i) => <td key={i} data-l={separation.cols[i + 1]}>{cell}</td>)}
              </tr>
            ))}
          </tbody>
        </table>
        <p className="fine">{separation.note}</p>
      </section>

      <section className="band" aria-labelledby="tune">
        <div className="intro"><h2 id="tune">{tune.title}</h2></div>
        <div className="tune">
          <div className="shots">
            <img src={asset(`media/shot-karaoke.${lang}.webp`)} alt={tune.karaokeAlt} width="1600" height="1000" loading="lazy" />
            <img src={asset(`media/shot-eq.${lang}.webp`)} alt={tune.eqAlt} width="1600" height="1000" loading="lazy" />
          </div>
          <dl className="facts">
            {tune.items.map((item) => <div key={item.name}><dt>{item.name}</dt><dd>{item.text}</dd></div>)}
          </dl>
        </div>
      </section>

      <section className="band pink" aria-labelledby="latency">
        <div className="intro"><h2 id="latency">{latency.title}</h2><p>{latency.text}</p></div>
        <div className="scale">
          {latency.bars.map((bar) => (
            <div className="bar" key={bar.name}>
              <p><strong>{bar.ms} {latency.unit}</strong>{bar.name}</p>
              <div style={{ width: `${(bar.ms / SCALE) * 100}%` }} />
            </div>
          ))}
          <ol className="zones">
            {latency.zones.map((zone, i) => {
              const from = i ? latency.zones[i - 1].to : 0
              return <li key={zone.to} style={{ flexGrow: zone.to - from }}><b>{from}</b><span>{zone.name}</span></li>
            })}
          </ol>
        </div>
        <p className="fine">{latency.note}</p>
      </section>

      <section className="band" aria-labelledby="limits">
        <div className="intro"><h2 id="limits">{limits.title}</h2></div>
        <dl className="facts four">
          {limits.items.map((item) => <div key={item.name}><dt>{item.name}</dt><dd>{item.text}</dd></div>)}
        </dl>
        <p className="after"><a className="button solid" href={to('download')}>{t.nav.download}</a></p>
      </section>

      <section className="band violet" aria-labelledby="open">
        <div className="intro"><h2 id="open">{open.title}</h2><p>{open.text}</p></div>
        <ul className="links">
          {open.links.map((link) => <li key={link.name}><a href={link.href}><strong>{link.name}</strong><span>{link.text}</span></a></li>)}
        </ul>
        <p className="fine">{open.license}</p>
      </section>
    </>
  )
}

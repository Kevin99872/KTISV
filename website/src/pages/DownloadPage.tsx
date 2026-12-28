import { useState } from 'react'
import { useContent } from '../content'
import { fileUrl, RELEASE, REPO, useRoute, type FileKey } from '../site'

function Code({ text }: { text: string }) {
  const t = useContent().download
  const [copied, setCopied] = useState(false)
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text)
      setCopied(true)
      setTimeout(() => setCopied(false), 2000)
    } catch { /* 沒有剪貼簿權限時,文字仍可手動選取 */ }
  }
  return (
    <div className="code">
      <pre tabIndex={0}><code>{text}</code></pre>
      <button type="button" onClick={copy} aria-live="polite">{copied ? t.copied : t.copy}</button>
    </div>
  )
}

export function DownloadPage() {
  const t = useContent().download
  const { to } = useRoute()
  const keys = Object.keys(RELEASE.files) as FileKey[]
  const featured = ['setup', 'portable', 'android'] as const
  return (
    <>
      <div className="band violet page-head">
        <h1>{t.title}</h1>
        <p className="lead">{t.lead}</p>
        <ul className="files">
          {featured.map((key) => {
            const file = RELEASE.files[key]
            return (
              <li key={key} className={key === 'setup' ? 'main' : undefined}>
                <h2>{t.files[key].name}</h2>
                <p>{t.files[key].text}</p>
                <a className={`button ${key === 'setup' ? 'solid' : 'line'}`} href={fileUrl(key)}
                  aria-label={`${t.get} ${file.name}`}>{t.get}</a>
                <p className="fine">{file.name}<br />{file.mb} MB</p>
              </li>
            )
          })}
        </ul>
        <p className="fine">
          {t.versionLabel} {RELEASE.version}　{t.dateLabel} <time dateTime={RELEASE.date}>{RELEASE.date}</time>　<a href={`${REPO}/releases/latest`}>{t.notes}</a>
        </p>
      </div>

      <section className="band" aria-labelledby="specs">
        <div className="intro"><h2 id="specs">{t.specs.title}</h2><p>{t.specs.text}</p></div>
        <table className="specs">
          <thead><tr>{t.specs.head.map((h, i) => <th key={i} scope="col">{h}</th>)}</tr></thead>
          <tbody>
            {t.specs.rows.map(([name, ...cells]) => (
              <tr key={name}><th scope="row">{name}</th>{cells.map((c, i) => <td key={i} data-label={t.specs.head[i + 1]}>{c}</td>)}</tr>
            ))}
          </tbody>
        </table>
        <p className="fine">{t.specs.note}</p>
      </section>

      <section className="band" aria-labelledby="install">
        <div className="intro"><h2 id="install">{t.installTitle}</h2></div>
        <div className="platforms">
          {t.platforms.map((p) => (
            <section key={p.id} id={p.id} aria-labelledby={`${p.id}-name`}>
              <div><h3 id={`${p.id}-name`}>{p.name}</h3><p className="status">{p.status}</p></div>
              <div>
                <ol className="steps">{p.steps.map((step, i) => <li key={i}>{step}</li>)}</ol>
                {p.files.length > 0 && (
                  <div className="actions">
                    {p.files.map((key) => (
                      <a key={key} className="button line" href={fileUrl(key)}>{RELEASE.files[key].name} · {RELEASE.files[key].mb} MB</a>
                    ))}
                  </div>
                )}
                {p.code && <Code text={p.code} />}
              </div>
            </section>
          ))}
        </div>
        <p className="after"><a className="button solid" href={to('guide')}>{t.next}</a></p>
      </section>

      <section className="band ink" aria-labelledby="checksum">
        <div className="intro"><h2 id="checksum">{t.checksum}</h2><p>{t.checksumText}</p></div>
        <Code text={`Get-FileHash .\\${RELEASE.files.setup.name}`} />
        <dl className="sums">
          {keys.map((key) => <div key={key}><dt>{RELEASE.files[key].name}</dt><dd><code>{RELEASE.files[key].sha256}</code></dd></div>)}
        </dl>
        <p className="fine">{t.legal}</p>
      </section>
    </>
  )
}

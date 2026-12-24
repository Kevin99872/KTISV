import { Fragment } from 'react'

/** 讓標題只在詞組之間換行,中文不會被切在詞的中間。 */
export const Phrases = ({ parts }: { parts: string[] }) => (
  <>{parts.map((part, i) => <Fragment key={part}>{i > 0 && ' '}<span className="phrase">{part}</span></Fragment>)}</>
)

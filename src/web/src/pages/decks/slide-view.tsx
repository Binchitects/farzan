// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { BarChart3, ImageIcon } from 'lucide-react'
import type { CSSProperties, ReactNode } from 'react'
import { MediaThumb } from '@/components/ui/media-modal'
import { Spinner } from '@/components/ui/spinner'
import { cn } from '@/lib/utils'
import { DeckChartView } from './deck-chart'
import { animationSteps, readableOn, type DeckItem, type DeckLook, type DeckTheme, type Slide, type SlideShape } from './decks-api'

/** The built-in look's theme: the app's blue and ink, its six accents. */
const builtIn: Record<string, string> = {
  dk1: '#1B1C1F', lt1: '#FFFFFF', dk2: '#1E3A5F', lt2: '#EEF1F5',
  accent1: '#2A78D6', accent2: '#EB6834', accent3: '#1BAF7A', accent4: '#EDA100', accent5: '#E87BA4', accent6: '#4A3AA7',
}

const rtl = /^[^\p{L}]*[֐-ࣿיִ-ﻼ]/u

/** A line of text, right to left when it reads so. */
function Line({ text, className }: { text: string; className?: string }) {
  return (
    <span dir={rtl.test(text) ? 'rtl' : undefined} className={className}>
      {text}
    </span>
  )
}

/** How a thing comes in on a click: its class (the animation, on the click that brings it in) and its style (hidden before). */
type Motion = (step: number) => { className?: string; style?: CSSProperties }

function Points({ items, className, from = 0, motion }: { items: string[]; className?: string; from?: number; motion?: Motion }) {
  return (
    <ul className={cn('grid content-start gap-[1.1cqw] text-[2.3cqw] leading-snug', className)}>
      {items.map((b, i) => (
        <li key={i} className={cn('flex gap-[1cqw]', motion?.(from + i).className)} style={motion?.(from + i).style}>
          <span className="text-[var(--deck-accent)]" aria-hidden="true">
            •
          </span>
          <Line text={b} />
        </li>
      ))}
    </ul>
  )
}

/** The outline of each shape kind in a 100 by 100 box (stretched to the shape's size); a line is drawn by its own element. */
const outlines: Record<Exclude<SlideShape['kind'], 'line'>, string> = {
  rect: 'M0 0H100V100H0Z',
  round: 'M14 0H86Q100 0 100 14V86Q100 100 86 100H14Q0 100 0 86V14Q0 0 14 0Z',
  ellipse: 'M50 0A50 50 0 1 1 50 100A50 50 0 1 1 50 0Z',
  triangle: 'M50 0L100 100H0Z',
  diamond: 'M50 0L100 50L50 100L0 50Z',
  pentagon: 'M50 0L100 38L81 100H19L0 38Z',
  hexagon: 'M25 0H75L100 50L75 100H25L0 50Z',
  star: 'M50 0L62 36H100L69 58L81 100L50 74L19 100L31 58L0 36H38Z',
  heart: 'M50 100C10 66 0 44 0 28C0 10 14 0 28 0C40 0 47 8 50 16C53 8 60 0 72 0C86 0 100 10 100 28C100 44 90 66 50 100Z',
  cloud: 'M25 90C8 90 0 76 6 62C0 46 14 32 30 36C34 14 62 8 72 28C90 22 104 42 94 58C102 76 90 90 75 90Z',
  'arrow-right': 'M0 28H62V0L100 50L62 100V72H0Z',
  'arrow-left': 'M100 28H38V0L0 50L38 100V72H100Z',
  'arrow-up': 'M28 100V38H0L50 0L100 38H72V100Z',
  'arrow-down': 'M28 0V62H0L50 100L100 62H72V0Z',
  chevron: 'M0 0H66L100 50L66 100H0L34 50Z',
  callout: 'M0 0H100V72H38L18 100L22 72H0Z',
  plus: 'M34 0H66V34H100V66H66V100H34V66H0V34H34Z',
  donut: 'M50 0A50 50 0 1 1 50 100A50 50 0 1 1 50 0ZM50 24A26 26 0 1 0 50 76A26 26 0 1 0 50 24Z',
}

/** A shape of the slide's own, placed in percent of the slide: filled, outlined and turned as it says, its words in the middle. */
function ShapeView({ shape, color, on, className, style }: { shape: SlideShape; color: (c: string | null | undefined) => string | undefined; on: (fill: string) => string; className?: string; style?: CSSProperties }) {
  const fill = color(shape.fill)
  const stroke = color(shape.line)
  const place = { left: `${shape.x}%`, top: `${shape.y}%`, width: `${shape.w}%`, height: `${shape.h}%`, transform: shape.rotation ? `rotate(${shape.rotation}deg)` : undefined, ...style }
  return (
    <div className={cn('absolute', className)} style={place} data-shape={shape.kind}>
      <svg viewBox="0 0 100 100" preserveAspectRatio="none" className="absolute inset-0 size-full overflow-visible" aria-hidden="true">
        {shape.kind === 'line' ? (
          <line x1="0" y1="50" x2="100" y2="50" stroke={stroke ?? 'currentColor'} strokeWidth="3" vectorEffect="non-scaling-stroke" strokeLinecap="round" />
        ) : (
          <path d={outlines[shape.kind]} fill={fill ?? 'none'} fillRule="evenodd" stroke={stroke ?? 'none'} strokeWidth={stroke ? 1.5 : 0} vectorEffect="non-scaling-stroke" />
        )}
      </svg>
      {shape.text && shape.kind !== 'line' && (
        <span className="absolute inset-0 flex items-center justify-center p-[6%] text-center text-[1.9cqw] leading-tight" style={{ color: fill ? on(fill) : undefined }}>
          <Line text={shape.text} />
        </span>
      )}
    </div>
  )
}

/** An item's heading and words, stacked. */
function Words({ item }: { item: DeckItem }) {
  return (
    <>
      {item.title && <Line text={item.title} className="font-bold" />}
      {item.text && <Line text={item.text} className="text-[var(--deck-muted)]" />}
    </>
  )
}

/**
 * One slide, 16:9, drawn as the PowerPoint file lays it out, in the template's or design's colours and fonts; its sizes
 * follow its width (container units), so a thumbnail and a full screen are the same slide. A thumbnail leaves charts out.
 * With a look and its number: the footer and "n / total" at the bottom, as the file has them.
 */
export function SlideView({ slide, theme, thumbnail, making, className, look, number, total, reveal, opens }: {
  slide: Slide; theme?: DeckTheme | null; thumbnail?: boolean; making?: boolean; className?: string; look?: DeckLook | null; number?: number; total?: number
  /** Presenting: how many clicks of the slide's animation have come (all of it when not said). */
  reveal?: number
  /** Its picture opens large when it is clicked (not where a click does something else: presenting, a thumbnail). */
  opens?: boolean
}) {
  const c = { ...builtIn, ...theme?.colors }
  const accents = [1, 2, 3, 4, 5, 6].map((i) => c[`accent${i}`] ?? builtIn[`accent${i}`]!)
  const on = (fill: string) => readableOn(fill, c.dk1!, c.lt1!)
  const style = {
    '--deck-ink': c.dk1,
    '--deck-paper': c.lt1,
    '--deck-title': c.dk2,
    '--deck-muted': c.dk2,
    '--deck-tint': c.lt2,
    '--deck-accent': c.accent1,
    fontFamily: `${theme?.fonts?.minor ? `"${theme.fonts.minor}", ` : ''}Calibri, Carlito, Inter Variable, ui-sans-serif, system-ui, sans-serif`,
  } as CSSProperties
  const heading = { fontFamily: theme?.fonts?.major ? `"${theme.fonts.major}", Calibri, Carlito, Inter Variable, sans-serif` : undefined }
  // Its animation: what has not come yet is hidden, what came on the last click comes in with the effect.
  const steps = animationSteps(slide)
  const effect = slide.animation ?? 'none'
  const motion: Motion = (step) => {
    if (reveal === undefined || steps === 0) return {}
    const k = slide.build === 'items' ? step : 0
    if (k >= reveal) return { style: { visibility: 'hidden' } }
    return k === reveal - 1 ? { className: `deck-in deck-in-${effect}` } : {}
  }
  const colour = (name: string | null | undefined) => (!name ? undefined : name.startsWith('#') ? name : ({ tx1: c.dk1, tx2: c.dk2, bg1: c.lt1, bg2: c.lt2 } as Record<string, string | undefined>)[name] ?? c[name])
  const title = slide.title ?? ''
  const picture = slide.picture
  const items = slide.items ?? []
  const pictureBox = (box: string) =>
    picture?.fileId ? (
      opens ? (
        <MediaThumb
          items={[{ key: picture.fileId, kind: 'image', name: picture.prompt || title || 'Picture', src: `/api/chat/attachments/${picture.fileId}/content` }]}
          className="size-full object-contain"
          buttonClassName={cn('rounded-none border-0', box)}
        />
      ) : (
        <img src={`/api/chat/attachments/${picture.fileId}/content`} alt={picture.prompt || title} className={cn('object-contain', box)} />
      )
    ) : picture ? (
      <div className={cn('flex flex-col items-center justify-center gap-[1cqw] rounded-[0.6cqw] bg-[var(--deck-muted)]/8 p-[2cqw] text-center text-[1.5cqw] text-[var(--deck-muted)]', box)}>
        {making ? <Spinner label="Making the picture" /> : <ImageIcon className="size-[4cqw]" aria-hidden="true" />}
        {!thumbnail && <span className="line-clamp-3 italic">{picture.prompt}</span>}
      </div>
    ) : null
  const centred = ['title', 'section', 'quote', 'closing'].includes(slide.layout)
  let body: ReactNode = null
  switch (slide.layout) {
    case 'two':
      body = (
        <>
          <Points items={slide.left ?? []} className="flex-1" motion={motion} />
          <Points items={slide.right ?? []} className="flex-1" from={slide.left?.length ?? 0} motion={motion} />
        </>
      )
      break
    case 'comparison':
      body = [
        { head: slide.leftTitle, points: slide.left ?? [], fill: accents[0]! },
        { head: slide.rightTitle, points: slide.right ?? [], fill: accents[1]! },
      ].map((side, i) => (
        <div key={i} className="flex min-w-0 flex-1 flex-col">
          <div className="px-[1cqw] py-[0.8cqw] text-center text-[2cqw] font-bold" style={{ background: side.fill, color: on(side.fill) }}>
            {side.head ?? ''}
          </div>
          <Points items={side.points} className="flex-1 bg-[var(--deck-tint)] p-[1.2cqw] text-[1.9cqw]" from={i === 0 ? 0 : (slide.left?.length ?? 0)} motion={motion} />
        </div>
      ))
      break
    case 'agenda':
      body = (
        <ol className={cn('grid flex-1 content-start gap-x-[3cqw] gap-y-[1.6cqw]', items.length > 4 && 'grid-cols-2')}>
          {items.map((item, i) => (
            <li key={i} className={cn('flex items-center gap-[1.4cqw] text-[2.2cqw]', motion(i).className)} style={motion(i).style}>
              <span className="flex size-[4.2cqw] shrink-0 items-center justify-center rounded-full text-[1.8cqw] font-bold" style={{ background: accents[0], color: on(accents[0]!) }}>
                {i + 1}
              </span>
              <span className="grid">
                <Words item={item} />
              </span>
            </li>
          ))}
        </ol>
      )
      break
    case 'table':
      body = slide.table ? (
        <table className="h-fit w-full border-collapse text-[1.6cqw]">
          <thead>
            <tr>
              {slide.table.columns.map((h, i) => (
                <th key={i} className="px-[1cqw] py-[0.7cqw] text-start font-bold" style={{ background: accents[0], color: on(accents[0]!) }}>
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {slide.table.rows.map((r, i) => (
              <tr key={i} className={i % 2 === 0 ? 'bg-[var(--deck-tint)]' : undefined}>
                {r.map((cell, j) => (
                  <td key={j} className="px-[1cqw] py-[0.6cqw]">
                    {cell}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      ) : null
      break
    case 'stats':
      body = items.map((item, i) => (
        <div key={i} className={cn('flex min-w-0 flex-1 flex-col items-center justify-center gap-[1cqw] text-center', motion(i).className)} style={motion(i).style}>
          <span className="text-[6.5cqw] leading-none font-bold" style={{ color: accents[i % 6], ...heading }}>
            {item.value ?? ''}
          </span>
          <span className="grid text-[1.9cqw]">
            <Words item={item} />
          </span>
        </div>
      ))
      break
    case 'cards':
      body = items.map((item, i) => (
        <div key={i} className={cn('flex min-w-0 flex-1 flex-col', motion(i).className)} style={motion(i).style}>
          <div className="h-[0.5cqw]" style={{ background: accents[i % 6] }} />
          <div className="grid flex-1 content-start gap-[0.6cqw] rounded-b-[1cqw] bg-[var(--deck-tint)] p-[1.5cqw] text-[1.8cqw]">
            <Words item={item} />
          </div>
        </div>
      ))
      break
    case 'process':
      body = items.map((item, i) => (
        <div key={i} className={cn('flex min-w-0 flex-1 flex-col gap-[1.5cqw]', motion(i).className)} style={motion(i).style}>
          <div
            className="flex h-[8cqw] items-center justify-center px-[2.5cqw] text-[1.9cqw] font-bold"
            style={{ background: accents[i % 6], color: on(accents[i % 6]!), clipPath: i === 0 ? 'polygon(0 0, 88% 0, 100% 50%, 88% 100%, 0 100%)' : 'polygon(0 0, 88% 0, 100% 50%, 88% 100%, 0 100%, 12% 50%)' }}
          >
            {item.title ?? `Step ${i + 1}`}
          </div>
          {item.text && <Line text={item.text} className="px-[1cqw] text-center text-[1.6cqw]" />}
        </div>
      ))
      break
    case 'timeline':
      body = (
        <div className="relative flex flex-1">
          <div className="absolute inset-x-0 top-[38%] h-[0.3cqw] bg-[var(--deck-muted)]" aria-hidden="true" />
          {items.map((item, i) => (
            <div key={i} className={cn('relative flex min-w-0 flex-1 flex-col items-center text-center', motion(i).className)} style={motion(i).style}>
              <span className="flex h-[36%] items-end pb-[1.2cqw] text-[1.9cqw] font-bold" style={{ color: accents[i % 6] }}>
                {item.title ?? ''}
              </span>
              <span className="size-[2.4cqw] -translate-y-1/2 rounded-full" style={{ background: accents[i % 6] }} aria-hidden="true" />
              {item.text && <Line text={item.text} className="px-[0.8cqw] text-[1.5cqw]" />}
            </div>
          ))}
        </div>
      )
      break
    case 'bullets':
      body = (
        <>
          <Points items={slide.bullets ?? []} className="flex-[56]" motion={motion} />
          {picture && pictureBox('flex-[41] min-w-0 h-full')}
        </>
      )
      break
    case 'chart':
      body = (
        <>
          <div className="relative min-w-0 flex-[66]">
            {slide.chart && slide.chart.categories.length > 0 && slide.chart.series.length > 0 ? (
              thumbnail ? (
                <BarChart3 className="absolute inset-0 m-auto size-[12cqw] text-[var(--deck-accent)]" aria-hidden="true" />
              ) : (
                <DeckChartView chart={slide.chart} accents={accents} ink={c.dk1!} label={title} />
              )
            ) : (
              <p className="absolute inset-0 m-auto h-fit text-center text-[1.8cqw] text-[var(--deck-muted)] italic">{slide.chart?.note ?? 'No numbers yet.'}</p>
            )}
          </div>
          {(slide.bullets?.length ?? 0) > 0 && <Points items={slide.bullets!} className="flex-[30] self-center text-[1.9cqw]" />}
        </>
      )
      break
    case 'picture':
      body = (
        <div className="flex min-w-0 flex-1 flex-col items-center gap-[1.5cqw]">
          {pictureBox('min-h-0 w-full flex-1')}
          {slide.subtitle && <Line text={slide.subtitle} className="text-[1.5cqw] text-[var(--deck-muted)]" />}
        </div>
      )
      break
  }

  return (
    <div
      className={cn('relative aspect-video w-full overflow-hidden bg-[var(--deck-paper)] text-start text-[var(--deck-ink)] [container-type:inline-size]', className)}
      style={style}
    >
      {look?.design === 'bold' && !theme?.width ? (
        <div className="absolute inset-y-0 left-0 w-[2.25%] bg-[var(--deck-accent)]" aria-hidden="true" />
      ) : (
        <div className="absolute inset-x-0 top-0 h-[0.6%] bg-[var(--deck-accent)]" aria-hidden="true" />
      )}
      {(slide.layout === 'title' || slide.layout === 'closing') && (
        <div className="absolute inset-x-[6%] top-[30%] grid gap-[1.6cqw]">
          <h2 className="text-[5cqw] leading-[1.05] font-bold text-[var(--deck-title)]" style={heading}>
            <Line text={title || (slide.layout === 'closing' ? 'Thank you' : '')} />
          </h2>
          <div className="h-[0.35cqw] w-[11%] bg-[var(--deck-accent)]" aria-hidden="true" />
          {slide.subtitle && <Line text={slide.subtitle} className="text-[2.5cqw] text-[var(--deck-muted)]" />}
          {slide.layout === 'closing' && (slide.bullets ?? []).map((b, i) => <Line key={i} text={b} className="text-[2cqw] text-[var(--deck-muted)]" />)}
        </div>
      )}
      {slide.layout === 'section' && (
        <div className="absolute inset-x-[6%] top-[34%] grid gap-[1.6cqw]">
          <h2 className="text-[4.6cqw] leading-tight font-bold text-[var(--deck-title)]" style={heading}>
            <Line text={title} />
          </h2>
          <div className="h-[0.35cqw] w-[11%] bg-[var(--deck-accent)]" aria-hidden="true" />
          {slide.subtitle && <Line text={slide.subtitle} className="text-[2.1cqw] text-[var(--deck-muted)]" />}
        </div>
      )}
      {slide.layout === 'quote' && (
        <figure className="absolute inset-x-[10%] inset-y-[18%] flex flex-col items-center justify-center gap-[2cqw] text-center">
          <blockquote className="text-[3.3cqw] leading-snug italic">
            <Line text={`“${slide.quote ?? title}”`} />
          </blockquote>
          {slide.by && <figcaption className="text-[1.9cqw] text-[var(--deck-muted)]">— {slide.by}</figcaption>}
        </figure>
      )}
      {!centred && (
        <>
          <h2 className="absolute inset-x-[6%] top-[5%] flex h-[16%] items-end text-[3.75cqw] leading-tight font-bold text-[var(--deck-title)]" style={heading}>
            <Line text={title} className="line-clamp-2" />
          </h2>
          <div
            className={cn('absolute inset-x-[6%] top-[25%] bottom-[8%] flex gap-[3cqw]', ['table', 'chart', 'picture'].includes(slide.layout) && motion(0).className)}
            style={['table', 'chart', 'picture'].includes(slide.layout) ? motion(0).style : undefined}
          >
            {body}
          </div>
        </>
      )}
      {look && number && total && slide.layout !== 'title' && slide.layout !== 'closing' && (
        <div className="absolute inset-x-[6%] bottom-[2%] flex justify-between text-[1.1cqw] text-[var(--deck-muted)]">
          <span>{look.footer ?? ''}</span>
          {look.numbers && <span>{`${number} / ${total}`}</span>}
        </div>
      )}
      {slide.shapes?.map((shape, j) => {
        const listed = (slide.bullets?.length ?? 0) + (slide.left?.length ?? 0) + (slide.right?.length ?? 0) + (slide.items?.length ?? 0)
        const m = motion(Math.max(listed, 1) + j)
        return <ShapeView key={j} shape={shape} color={colour} on={on} className={m.className} style={m.style} />
      })}
    </div>
  )
}

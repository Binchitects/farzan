// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { Camera, FileText, Mic, MonitorUp, Radio, Square } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import { PageHeader } from '@/components/app/page-header'
import { AiNotice } from '@/components/app/ai-notice'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Textarea } from '@/components/ui/input'
import { api, errorMessage } from '@/lib/api'
import { configQuery } from './chat/api'
import { pcm16, silent, tail } from './live-input'

interface Said {
  seq: number
  kind: 'answer' | 'heard' | 'error'
  text: string
  at: number
}

/** A source feeding the session until it is stopped. */
interface Source {
  name: 'camera' | 'screen' | 'microphone' | 'file'
  stop: () => void
}

/**
 * A live session: a model fed as things happen (lines typed or followed from a file, camera or screen frames, the
 * microphone) that keeps answering about what you asked it to watch for, while this page is open.
 */
export function LivePage() {
  const config = useQuery(configQuery)
  const models = config.data?.models ?? []
  const [model, setModel] = useState('')
  const chosen = models.find((m) => m.name === model) ?? models.find((m) => m.name === config.data?.model) ?? models[0]
  const [watch, setWatch] = useState('')
  const [lines, setLines] = useState('')
  const [session, setSession] = useState<string | null>(null)
  const [said, setSaid] = useState<Said[]>([])
  const [error, setError] = useState<string | null>(null)
  const [source, setSource] = useState<Source | null>(null)
  const video = useRef<HTMLVideoElement>(null)
  const current = useRef<Source | null>(null)

  // The server lets the camera be asked for only by this page as loaded from its own address: reached from another page, load it so.
  useEffect(() => {
    const [loaded] = performance.getEntriesByType('navigation')
    if (loaded && new URL(loaded.name).pathname !== window.location.pathname) window.location.replace(window.location.href)
  }, [])

  const feed = (next: Source | null) => {
    current.current?.stop()
    current.current = next
    setSource(next)
  }

  useEffect(() => {
    if (!session) return
    const events = new EventSource(`/api/streams/${session}/events`)
    for (const kind of ['answer', 'heard', 'error'] as const) {
      events.addEventListener(`stream.${kind}`, (e) => {
        const m = e as MessageEvent<string>
        if (!m.data) return
        const data = JSON.parse(m.data) as { text: string; at: number }
        const seq = Number(m.lastEventId)
        setSaid((s) => (s.some((x) => x.seq === seq) ? s : [...s, { seq, kind, text: data.text, at: data.at }]))
      })
    }
    events.addEventListener('stream.closed', () => {
      events.close()
      feed(null)
      setSession(null)
    })
    return () => events.close()
  }, [session])

  // Leaving the page stops the sources and closes the session.
  const open = useRef<string | null>(null)
  useEffect(() => {
    open.current = session
  }, [session])
  useEffect(
    () => () => {
      current.current?.stop()
      if (open.current) void api(`/api/streams/${open.current}`, { method: 'DELETE', keepalive: true }).catch(() => {})
    },
    [],
  )

  const send = (body: unknown, type?: string) =>
    session
      ? api(`/api/streams/${session}/input`, { body, headers: type ? { 'Content-Type': type } : undefined }).catch((e: unknown) => setError(errorMessage(e)))
      : Promise.resolve()

  const start = async () => {
    setError(null)
    setSaid([])
    try {
      const made = await api<{ id: string }>('/api/streams', { body: { model: chosen?.name, watch } })
      setSession(made.id)
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  const stop = async () => {
    feed(null)
    if (session) await api(`/api/streams/${session}`, { method: 'DELETE' }).catch((e: unknown) => setError(errorMessage(e)))
    setSession(null)
  }

  /** A frame every few seconds from the camera or the screen. */
  const look = async (name: 'camera' | 'screen') => {
    setError(null)
    try {
      const stream = name === 'camera' ? await navigator.mediaDevices.getUserMedia({ video: true }) : await navigator.mediaDevices.getDisplayMedia({ video: true })
      const player = video.current!
      player.srcObject = stream
      await player.play()
      const frame = () => {
        if (!player.videoWidth) return
        const canvas = document.createElement('canvas')
        canvas.width = Math.min(1024, player.videoWidth)
        canvas.height = Math.round((player.videoHeight * canvas.width) / player.videoWidth)
        canvas.getContext('2d')!.drawImage(player, 0, 0, canvas.width, canvas.height)
        void send({ image: canvas.toDataURL('image/jpeg', 0.7) })
      }
      const timer = setInterval(frame, 5000)
      feed({ name, stop: () => (clearInterval(timer), stream.getTracks().forEach((t) => t.stop()), (player.srcObject = null)) })
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  /** The microphone, four seconds at a time (quiet pieces are not sent). */
  const listen = async () => {
    setError(null)
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true })
      const audio = new AudioContext({ sampleRate: 16000 })
      const node = audio.createScriptProcessor(4096, 1, 1)
      let held: Float32Array[] = []
      let length = 0
      node.onaudioprocess = (e) => {
        held.push(new Float32Array(e.inputBuffer.getChannelData(0)))
        length += e.inputBuffer.length
        if (length < audio.sampleRate * 4) return
        const piece = held
        held = []
        length = 0
        if (!silent(piece)) void send(new Blob([pcm16(piece)]), `audio/pcm;rate=${audio.sampleRate}`)
      }
      audio.createMediaStreamSource(stream).connect(node)
      node.connect(audio.destination)
      feed({ name: 'microphone', stop: () => (node.disconnect(), void audio.close(), stream.getTracks().forEach((t) => t.stop())) })
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  /** A file's new lines as it grows (where the browser can read it again), else its end once. */
  const follow = async (file: () => Promise<File>, again: boolean) => {
    let read = -1
    const next = async () => {
      try {
        const now = await file()
        const { text, at } = await tail(now, read)
        read = at
        if (text) await send({ text })
      } catch (e) {
        setError(errorMessage(e))
        feed(null)
      }
    }
    await next()
    if (!again) return
    const timer = setInterval(() => void next(), 3000)
    feed({ name: 'file', stop: () => clearInterval(timer) })
  }

  const picker = (window as unknown as { showOpenFilePicker?: () => Promise<{ getFile: () => Promise<File> }[]> }).showOpenFilePicker

  return (
    <div className="space-y-4">
      <PageHeader
        title="Live"
        description="Feed a model as things happen: log lines, camera or screen frames, the microphone. It keeps answering about what you asked it to watch for, while this page is open. Each turn is billed as a request."
      />
      {error && <Alert variant="destructive">{error}</Alert>}
      <Card>
        <CardContent className="space-y-3 pt-4">
          <Field label="Model" className="max-w-sm">
            <Select value={chosen?.name ?? ''} disabled={!!session} onValueChange={setModel}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {models.map((m) => (
                  <SelectItem key={m.name} value={m.name}>
                    {m.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <Field label="What to watch for">
            <Textarea rows={2} maxLength={4000} value={watch} disabled={!!session} onChange={(e) => setWatch(e.target.value)} placeholder="Errors, and what probably caused them" />
          </Field>
          {session ? (
            <Button variant="secondary" onClick={() => void stop()}>
              <Square /> Stop
            </Button>
          ) : (
            <Button onClick={() => void start()} disabled={!watch.trim() || !chosen}>
              <Radio /> Start
            </Button>
          )}
        </CardContent>
      </Card>

      {session && (
        <Card>
          <CardHeader>
            <CardTitle>Input</CardTitle>
          </CardHeader>
          <CardContent className="space-y-3">
            <Field label="Lines">
              <Textarea rows={3} value={lines} onChange={(e) => setLines(e.target.value)} />
            </Field>
            <div className="flex flex-wrap items-center gap-2">
              <Button
                variant="secondary"
                disabled={!lines.trim()}
                onClick={() => {
                  void send({ text: lines })
                  setLines('')
                }}
              >
                Send lines
              </Button>
              {source ? (
                <Button variant="secondary" onClick={() => feed(null)}>
                  <Square /> Stop the {source.name}
                </Button>
              ) : (
                <>
                  {picker ? (
                    <Button variant="outline" onClick={() => void picker().then(([h]) => follow(() => h!.getFile(), true)).catch(() => {})}>
                      <FileText /> Follow a file
                    </Button>
                  ) : (
                    <label className="border-input inline-flex h-9 cursor-pointer items-center gap-2 rounded-md border px-3 text-sm">
                      <FileText className="size-4" /> Add a file's end
                      <input type="file" className="sr-only" onChange={(e) => e.target.files?.[0] && void follow(() => Promise.resolve(e.target.files![0]!), false)} />
                    </label>
                  )}
                  <Button variant="outline" onClick={() => void listen()}>
                    <Mic /> Microphone
                  </Button>
                  {chosen?.vision && (
                    <>
                      <Button variant="outline" onClick={() => void look('camera')}>
                        <Camera /> Camera
                      </Button>
                      <Button variant="outline" onClick={() => void look('screen')}>
                        <MonitorUp /> Screen
                      </Button>
                    </>
                  )}
                </>
              )}
            </div>
            <video ref={video} muted playsInline className={source?.name === 'camera' || source?.name === 'screen' ? 'max-h-60 rounded-md' : 'hidden'} />
          </CardContent>
        </Card>
      )}

      {(session || said.length > 0) && (
        <Card>
          <CardHeader>
            <CardTitle>What it says</CardTitle>
          </CardHeader>
          <CardContent className="space-y-2" aria-live="polite">
            {said.length === 0 && <p className="text-muted-foreground text-sm">Nothing yet. It speaks when there is something worth telling.</p>}
            {said.map((s) => (
              <p key={s.seq} className={s.kind === 'heard' ? 'text-muted-foreground text-sm' : s.kind === 'error' ? 'text-destructive text-sm' : 'text-sm whitespace-pre-wrap'}>
                <span className="text-muted-foreground mr-2 tabular-nums">{new Date(s.at * 1000).toLocaleTimeString()}</span>
                {s.kind === 'heard' ? `Heard: ${s.text}` : s.text}
              </p>
            ))}
            <AiNotice />
          </CardContent>
        </Card>
      )}
    </div>
  )
}

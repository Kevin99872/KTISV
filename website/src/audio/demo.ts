// 首頁的試聽示範:伴奏、原唱、你的聲音三條音軌由 tools/make-demo-audio.py 生成(原創、不含任何錄音),
// 在瀏覽器裡接成和 KTISV 一樣的雙路混音。完全不使用訪客的麥克風。

const RATE = 44100
const BEAT = 60 / 92
const LOOP = BEAT * 16
const PAD = 0.5 // 音檔在循環段前後各多留的秒數

const filter = (ctx: BaseAudioContext, type: BiquadFilterType, frequency: number, q = 0.7) => {
  const node = ctx.createBiquadFilter()
  node.type = type
  node.frequency.value = frequency
  node.Q.value = q
  return node
}

export type DemoState = { strip: boolean; monitor: boolean; echo: boolean; output: 'phones' | 'discord' }
export type Levels = { music: number; vocal: number; mic: number }

/** 中央消除:與 KTISV.Native/Dsp/CenterSeparator.cs 同一條式子,分頻點也相同(180 / 9000 Hz)。 */
export function centreCancel(ctx: BaseAudioContext, input: AudioNode) {
  const split = ctx.createChannelSplitter(2)
  const merge = ctx.createChannelMerger(2)
  const mid = ctx.createGain()
  const side = ctx.createGain()
  const minus = ctx.createGain()
  const flip = ctx.createGain()
  const keep = ctx.createGain()
  const centre = ctx.createGain()
  for (const node of [mid, side, minus, flip, keep, centre]) {
    node.channelCount = 1
    node.channelCountMode = 'explicit'
  }
  mid.gain.value = 0.5
  side.gain.value = 0.5
  minus.gain.value = -1
  flip.gain.value = -1
  keep.gain.value = 0
  input.connect(split)
  split.connect(mid, 0)
  split.connect(mid, 1)
  split.connect(side, 0)
  split.connect(minus, 1).connect(side)
  mid.connect(centre)
  mid.connect(filter(ctx, 'lowpass', 180, -3.01)).connect(keep)
  mid.connect(filter(ctx, 'highpass', 9000, -3.01)).connect(keep)
  side.connect(merge, 0, 0)
  side.connect(flip).connect(merge, 0, 1)
  for (const node of [centre, keep]) {
    node.connect(merge, 0, 0)
    node.connect(merge, 0, 1)
  }
  return { output: merge as AudioNode, keep: keep.gain, centre: centre.gain }
}

const loadStems = (ctx: BaseAudioContext) => Promise.all(['band', 'singer', 'you'].map(async (name) => {
  const response = await fetch(`${import.meta.env.BASE_URL}audio/${name}.mp3`)
  if (!response.ok) throw new Error(`${name}: ${response.status}`)
  return ctx.decodeAudioData(await response.arrayBuffer())
}))

export async function startDemo(initial: DemoState) {
  const ctx = new AudioContext({ sampleRate: RATE })
  // 要在使用者點擊的當下就恢復,等算完再叫可能被瀏覽器擋下
  const resumed = ctx.resume()
  const stems = await loadStems(ctx)
  await resumed

  const [music, vocal, mic] = stems.map((buffer) => {
    const node = ctx.createBufferSource()
    node.buffer = buffer
    node.loop = true
    node.loopStart = PAD
    node.loopEnd = PAD + LOOP
    return node
  })
  const meter = (node: AudioNode) => {
    const analyser = ctx.createAnalyser()
    analyser.fftSize = 1024
    node.connect(analyser)
    return analyser
  }
  const meters = { music: meter(music), vocal: meter(vocal), mic: meter(mic) }

  const song = ctx.createGain()
  song.channelCount = 2
  song.channelCountMode = 'explicit'
  music.connect(song)
  vocal.connect(song)
  const cancel = centreCancel(ctx, song)

  const dry = ctx.createGain()
  const delay = ctx.createDelay(1)
  const feedback = ctx.createGain()
  const wet = ctx.createGain()
  delay.delayTime.value = 0.26
  feedback.gain.value = 0.42
  mic.connect(dry)
  mic.connect(delay)
  const damp = filter(ctx, 'lowpass', 3000)
  delay.connect(damp).connect(feedback).connect(delay)
  damp.connect(wet).connect(dry)

  const monitor = ctx.createGain()
  const phones = ctx.createGain()
  const discord = ctx.createGain()
  dry.connect(monitor).connect(phones)
  dry.connect(discord)
  cancel.output.connect(phones)
  cancel.output.connect(discord)
  const master = ctx.createGain()
  master.gain.value = 0.75
  const limiter = ctx.createDynamicsCompressor()
  limiter.threshold.value = -6
  limiter.ratio.value = 12
  phones.connect(master)
  discord.connect(master)
  master.connect(limiter).connect(ctx.destination)

  const update = (state: DemoState, ramp = 0.03) => {
    const set = (param: AudioParam, value: number) => param.setTargetAtTime(value, ctx.currentTime, ramp)
    set(cancel.centre, state.strip ? 0 : 1)
    set(cancel.keep, state.strip ? 1 : 0)
    set(monitor.gain, state.monitor ? 1 : 0)
    set(wet.gain, state.echo ? 0.5 : 0)
    set(phones.gain, state.output === 'phones' ? 1 : 0)
    set(discord.gain, state.output === 'discord' ? 1 : 0)
  }
  update(initial, 0.001)
  const at = ctx.currentTime + 0.05
  for (const node of [music, vocal, mic]) node.start(at, PAD)

  const data = new Float32Array(1024)
  const level = (analyser: AnalyserNode) => {
    analyser.getFloatTimeDomainData(data)
    let sum = 0
    for (const v of data) sum += v * v
    return Math.min(1, Math.sqrt(sum / data.length) * 5)
  }
  return {
    update,
    levels: (): Levels => ({ music: level(meters.music), vocal: level(meters.vocal), mic: level(meters.mic) }),
    stop: () => void ctx.close(),
  }
}
export type Demo = Awaited<ReturnType<typeof startDemo>>

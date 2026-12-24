// 首頁的試聽示範:原創的四小節循環,全部即時合成,不含任何錄音。
// 三條音軌(伴奏、原唱、你的聲音)先離線算好,再接成和 KTISV 一樣的雙路混音。

const RATE = 44100
const BEAT = 60 / 92
const LOOP = BEAT * 16
const hz = (midi: number) => 440 * 2 ** ((midi - 69) / 12)

// F – G – Em – Am
const CHORDS = [[53, 57, 60, 64], [55, 59, 62, 65], [52, 55, 59, 62], [57, 60, 64, 67]]
const BASS = [41, 43, 40, 45]
// [起拍, 拍長, 音高]
const MELODY: [number, number, number][] = [
  [0, 1.5, 69], [1.5, 0.5, 67], [2, 1, 69], [3, 1, 72],
  [4, 1.5, 71], [5.5, 0.5, 69], [6, 2, 67],
  [8, 1, 67], [9, 0.5, 69], [9.5, 0.5, 67], [10, 1, 64], [11, 1, 67],
  [12, 1.5, 69], [13.5, 0.5, 71], [14, 1.8, 72],
]

const tone = (
  ctx: BaseAudioContext, out: AudioNode, type: OscillatorType, freq: number,
  at: number, length: number, peak: number, attack: number, release: number,
) => {
  const osc = ctx.createOscillator()
  const env = ctx.createGain()
  osc.type = type
  osc.frequency.value = freq
  env.gain.setValueAtTime(0, at)
  env.gain.linearRampToValueAtTime(peak, at + attack)
  env.gain.setValueAtTime(peak, Math.max(at + attack, at + length - release))
  env.gain.linearRampToValueAtTime(0, at + length + release)
  osc.connect(env).connect(out)
  osc.start(at)
  osc.stop(at + length + release + 0.02)
  return osc
}

const pan = (ctx: BaseAudioContext, out: AudioNode, value: number) => {
  const node = ctx.createStereoPanner()
  node.pan.value = value
  node.connect(out)
  return node
}

const filter = (ctx: BaseAudioContext, type: BiquadFilterType, frequency: number, q = 0.7) => {
  const node = ctx.createBiquadFilter()
  node.type = type
  node.frequency.value = frequency
  node.Q.value = q
  return node
}

function band(ctx: OfflineAudioContext, start: number) {
  const soft = filter(ctx, 'lowpass', 2400)
  soft.connect(ctx.destination)
  const left = pan(ctx, soft, -0.95)
  const right = pan(ctx, soft, 0.95)
  const low = filter(ctx, 'lowpass', 420)
  low.connect(ctx.destination)

  CHORDS.forEach((chord, bar) => {
    const at = start + bar * BEAT * 4
    // 左右各彈不同的音,拿掉中央之後伴奏才留得住 —— 真實歌曲的混音也是這樣擺
    chord.forEach((note, i) => tone(ctx, i % 2 ? right : left, 'triangle', hz(note), at, BEAT * 3.9, 0.075, 0.12, 0.2))
    for (let step = 0; step < 8; step++) {
      const note = chord[[0, 2, 1, 3, 2, 3, 1, 2][step]] + 12
      tone(ctx, step % 2 ? right : left, 'triangle', hz(note), at + step * BEAT / 2, 0.03, 0.17, 0.004, 0.32)
    }
    for (const beat of [0, 1.5, 2, 3.5]) tone(ctx, low, 'sawtooth', hz(BASS[bar]), at + beat * BEAT, BEAT * 0.42, 0.17, 0.01, 0.06)
    for (const beat of [0, 2]) {
      const kick = tone(ctx, low, 'sine', 120, at + beat * BEAT, 0.05, 0.42, 0.003, 0.14)
      kick.frequency.setValueAtTime(130, at + beat * BEAT)
      kick.frequency.exponentialRampToValueAtTime(48, at + beat * BEAT + 0.09)
    }
  })

  const noise = ctx.createBuffer(1, RATE * 0.05, RATE)
  const data = noise.getChannelData(0)
  let seed = 7
  for (let i = 0; i < data.length; i++) {
    seed = (seed * 16807) % 2147483647
    data[i] = (seed / 1073741824 - 1) * (1 - i / data.length) ** 3
  }
  const hat = filter(ctx, 'highpass', 7500)
  hat.connect(ctx.destination)
  for (let i = 0; i < 16; i++) {
    const src = ctx.createBufferSource()
    const gain = ctx.createGain()
    src.buffer = noise
    gain.gain.value = 0.09
    src.connect(gain).connect(pan(ctx, hat, i % 2 ? 0.5 : -0.5))
    src.start(start + (i + 0.5) * BEAT)
  }
}

/** 鋸齒波過三個共振峰,聽起來像在唱「啊」。 */
function voice(ctx: OfflineAudioContext, start: number, octave: number, formants: number[], vibrato: number) {
  const out = ctx.createGain()
  out.gain.value = 1.9
  out.connect(ctx.destination)
  const source = ctx.createGain()
  formants.forEach((f, i) => {
    const peak = filter(ctx, 'bandpass', f, 5 + i * 2)
    const level = ctx.createGain()
    level.gain.value = [1, 0.55, 0.22][i]
    source.connect(peak).connect(level).connect(out)
  })
  const lfo = ctx.createOscillator()
  const depth = ctx.createGain()
  lfo.frequency.value = vibrato
  depth.gain.value = 22
  lfo.connect(depth)
  lfo.start()
  for (const [beat, length, note] of MELODY) {
    const osc = tone(ctx, source, 'sawtooth', hz(note + octave), start + beat * BEAT, length * BEAT - 0.09, 0.5, 0.05, 0.08)
    osc.detune.setValueAtTime(-60, start + beat * BEAT)
    osc.detune.linearRampToValueAtTime(0, start + beat * BEAT + 0.07)
    depth.connect(osc.detune)
  }
}

/** 算兩輪只取第二輪,尾音才會接回開頭,循環處沒有斷點。 */
async function renderLoop(channels: number, draw: (ctx: OfflineAudioContext, start: number) => void) {
  const frames = Math.round(LOOP * RATE)
  const ctx = new OfflineAudioContext(channels, frames * 2, RATE)
  draw(ctx, 0)
  draw(ctx, LOOP)
  const full = await ctx.startRendering()
  const loop = new AudioBuffer({ numberOfChannels: channels, length: frames, sampleRate: RATE })
  for (let c = 0; c < channels; c++) loop.copyToChannel(full.getChannelData(c).subarray(frames), c)
  return loop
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

export const renderStems = () => Promise.all([
  renderLoop(2, band),
  renderLoop(1, (ctx, at) => voice(ctx, at, 0, [800, 1350, 2900], 5.8)),
  renderLoop(1, (ctx, at) => voice(ctx, at, -12, [620, 1080, 2500], 5.1)),
])

export async function startDemo(initial: DemoState) {
  const ctx = new AudioContext({ sampleRate: RATE })
  // 要在使用者點擊的當下就恢復,等算完再叫可能被瀏覽器擋下
  const resumed = ctx.resume()
  const stems = await renderStems()
  await resumed

  const [music, vocal, mic] = stems.map((buffer) => {
    const node = ctx.createBufferSource()
    node.buffer = buffer
    node.loop = true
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
  for (const node of [music, vocal, mic]) node.start(at)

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

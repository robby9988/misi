/** Native inference preserves language hints, bounded segments, and Electron-safe buffers. */
import { expect, it, vi } from 'vitest'
import { Config } from '../src/config.ts'
import { createTranscriber, decodePcm16Le } from '../src/inference.ts'

const native = vi.hoisted(() => ({
  speech: true,
  texts: ['第一句。', '第二句。'],
  configs: [] as object[],
  front: vi.fn(),
  resets: vi.fn(),
  accepted: [] as number[],
  windows: [] as number[],
  starts: [] as number[],
  heads: [] as number[],
  streamOptions: [] as Array<[string, string]>,
  probeText: 'hello world',
  recognizerBuilds: 0,
  lifecycle: [] as string[],
  failNextBuild: false,
}))
vi.mock('node:module', () => {
  return { createRequire: () => () => ({
    readWave: () => ({ samples: new Float32Array(160), sampleRate: 16000 }),
    OfflineRecognizer: class {
      readonly id: number
      constructor(config: object) {
        if (native.failNextBuild) {
          native.failNextBuild = false
          throw new Error('simulated build failure')
        }
        this.id = ++native.recognizerBuilds
        native.lifecycle.push(`build:${String(this.id)}`)
        native.configs.push(structuredClone(config))
      }
      free() { native.lifecycle.push(`free:${String(this.id)}`) }
      setConfig(config: object) { native.configs.push(structuredClone(config)) }
      createStream() {
        return {
          setOption: (key: string, value: string) => { native.streamOptions.push([key, value]) },
          acceptWaveform: ({ samples }: { samples: Float32Array }) => {
            native.accepted.push(samples.length); native.heads.push(samples[0] ?? 0)
          },
        }
      }
      decode() {}
      getResult() { return { text: native.texts.shift() ?? native.probeText } }
    },
    Vad: class {
      ready = false
      constructor(config: object) { native.configs.push(structuredClone(config)) }
      acceptWaveform(samples: Float32Array) { native.windows.push(samples.length); this.ready = native.speech }
      isEmpty() { return !this.ready }
      front(externalBuffer: false) {
        native.front(externalBuffer)
        return { start: native.starts.shift() ?? 0, samples: new Float32Array(512).fill(0.5) }
      }
      pop() { this.ready = false }
      reset() { native.resets(); this.ready = false }
      flush() {}
    },
  }) }
})
function wave(samples = 1024, first = 0): Uint8Array {
  const b = Buffer.alloc(44 + samples * 2)
  b.write('RIFF'); b.writeUInt32LE(b.length - 8, 4); b.write('WAVEfmt ', 8); b.writeUInt32LE(16, 16)
  b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22); b.writeUInt32LE(16000, 24); b.writeUInt32LE(32000, 28)
  b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34); b.write('data', 36); b.writeUInt32LE(samples * 2, 40)
  for (let i = 0; i < samples; i++) b.writeInt16LE(first + i, 44 + i * 2)
  return b
}
it('loads one model pair, carries language changes, and copies VAD buffers for Electron', () => {
  const transcribe = createTranscriber(Object.assign(Config({ dataRoot: '/cache' }), { model: '/model', tokens: '/tokens', vad: '/vad' }))
  const result = transcribe(wave(), 'zh')
  expect(result).toMatchObject({ text: '第一句。 第二句。', audioSeconds: 1024 / 16000 })
  expect(result.inferenceSeconds).toBeGreaterThanOrEqual(0)
  expect(native.accepted).toEqual([512, 512])
  expect(native.front).toHaveBeenCalledWith(false)
  expect(native.configs.at(-1)).toMatchObject({ modelConfig: { senseVoice: { language: 'zh', useInverseTextNormalization: 1 } } })
  native.speech = false
  expect(transcribe(wave(100), 'en').text).toBe('')
  expect(native.configs.at(-1)).toMatchObject({ modelConfig: { senseVoice: { language: 'en' } } })
  expect(native.resets).toHaveBeenCalledTimes(2)
  expect(native.windows.at(-1)).toBe(100)
})
it('rejects unsupported language, malformed audio and recordings above the worker limit', () => {
  const transcribe = createTranscriber(Object.assign(Config({ dataRoot: '/cache', maxAudioBytes: 64 }), { model: '/model', tokens: '/tokens', vad: '/vad' }))
  expect(() => transcribe(wave(1), 'invalid')).toThrow('language')
  expect(() => transcribe(new Uint8Array(46), 'zh')).toThrow('WAV')
  expect(() => transcribe(wave(), 'zh')).toThrow('byte limit')
})
it('restores the onset a cold VAD reports late, for the first segment only and within the window', () => {
  const transcribe = createTranscriber(Object.assign(Config({ dataRoot: '/cache' }), { model: '/model', tokens: '/tokens', vad: '/vad' }))
  const run = (start: number, samples: number, first = 0): void => {
    native.speech = true; native.accepted.length = 0; native.heads.length = 0
    native.starts = [start]; native.texts = ['第一句。', '第二句。']
    transcribe(wave(samples, first), 'zh')
  }
  run(900, 1024, 1000)
  expect(native.accepted).toEqual([900 + 512, 512])
  expect(native.heads[0]).toBeCloseTo(1000 / 32768, 6)
  expect(native.heads[1]).toBeCloseTo(0.5, 6)
  run(6000, 8192)
  expect(native.accepted[0]).toBe(0.3 * 16000 + 512)
  run(0, 1024)
  expect(native.accepted).toEqual([512, 512])
  const off = createTranscriber(Object.assign(Config({ dataRoot: '/cache', vadOnsetPaddingSeconds: 0 }), { model: '/model', tokens: '/tokens', vad: '/vad' }))
  native.speech = true; native.accepted.length = 0
  native.starts = [900]; native.texts = ['第一句。', '第二句。']
  off(wave(1024, 1000), 'zh')
  expect(native.accepted).toEqual([512, 512])
})

it('runs qwen3-asr with per-stream options and hotword casing without rebuilding', () => {
  native.recognizerBuilds = 0
  native.streamOptions.length = 0
  native.speech = true
  native.texts = ['hello', 'typescript']
  const transcribe = createTranscriber(Object.assign(
    Config({ dataRoot: '/cache', modelFamily: 'qwen3-asr' }),
    { convFrontend: '/conv', encoder: '/enc', decoder: '/dec', tokenizerDir: '/tok', vad: '/vad' },
  ))
  expect(native.recognizerBuilds).toBe(1)
  const result = transcribe(wave(), 'es', { hotwords: ['TypeScript', 'typescript'] })
  expect(result.text).toBe('hello TypeScript')
  expect(native.streamOptions).toEqual([
    ['hotwords', 'TypeScript'],
    ['language', 'Spanish'],
    ['hotwords', 'TypeScript'],
    ['language', 'Spanish'],
  ])
  native.streamOptions.length = 0
  native.texts = ['plain', '']
  expect(transcribe(wave(), 'auto').text).toBe('plain')
  expect(native.streamOptions).toEqual([])
  expect(native.recognizerBuilds).toBe(1)
})

it('caps funasr-nano VAD at 20s, runs CPU probe, and rebuilds only on final language or new hotwords', () => {
  native.recognizerBuilds = 0
  native.configs.length = 0
  native.texts = []
  native.probeText = ''
  expect(() => createTranscriber(Object.assign(
    Config({ dataRoot: '/cache', modelFamily: 'funasr-nano', segmentSeconds: 30 }),
    { encoderAdaptor: '/ea', llm: '/llm', embedding: '/emb', tokenizerDir: '/tok', probeAudio: '/probe.wav', vad: '/vad', runCpuProbe: true },
  ))).toThrow('empty output')

  native.recognizerBuilds = 0
  native.configs.length = 0
  native.texts = []
  native.probeText = 'usable output'
  const transcribe = createTranscriber(Object.assign(
    Config({ dataRoot: '/cache', modelFamily: 'funasr-nano', segmentSeconds: 30 }),
    { encoderAdaptor: '/ea', llm: '/llm', embedding: '/emb', tokenizerDir: '/tok', probeAudio: '/probe.wav', vad: '/vad', runCpuProbe: true },
  ))
  expect(native.configs[0]).toMatchObject({ sileroVad: { maxSpeechDuration: 20 } })
  expect(native.recognizerBuilds).toBe(1)

  native.speech = true
  native.texts = ['alpha', '']
  expect(transcribe(wave(), 'zh', { preview: true, hotwords: ['Alpha'] }).text).toBe('Alpha')
  expect(native.recognizerBuilds).toBe(1)

  native.texts = ['alpha', '']
  expect(transcribe(wave(), 'auto', { hotwords: [] }).text).toBe('alpha')
  expect(native.recognizerBuilds).toBe(1)

  native.texts = ['alpha', '']
  expect(transcribe(wave(), 'auto', { hotwords: ['Alpha'] }).text).toBe('Alpha')
  expect(native.recognizerBuilds).toBe(2)

  native.texts = ['alpha', '']
  expect(transcribe(wave(), 'auto', { hotwords: ['Alpha'] }).text).toBe('Alpha')
  expect(native.recognizerBuilds).toBe(2)

  native.texts = ['alpha', '']
  expect(transcribe(wave(), 'zh').text).toBe('alpha')
  expect(native.recognizerBuilds).toBe(3)
  expect(native.configs.at(-1)).toMatchObject({ modelConfig: { funasrNano: { language: '中文', hotwords: 'Alpha' } } })
})

it('applies hotword casing for sensevoice requests', () => {
  native.speech = true
  native.texts = ['use cordis', '']
  const transcribe = createTranscriber(Object.assign(Config({ dataRoot: '/cache' }), { model: '/model', tokens: '/tokens', vad: '/vad' }))
  expect(transcribe(wave(), 'en', { hotwords: ['Cordis'] }).text).toBe('use Cordis')
})

it('skips funasr-nano startup probe when not requested', () => {
  native.recognizerBuilds = 0
  native.configs.length = 0
  createTranscriber(Object.assign(
    Config({ dataRoot: '/cache', modelFamily: 'funasr-nano', segmentSeconds: 10 }),
    { encoderAdaptor: '/ea', llm: '/llm', embedding: '/emb', tokenizerDir: '/tok', vad: '/vad' },
  ))
  expect(native.configs[0]).toMatchObject({ sileroVad: { maxSpeechDuration: 10 } })
  expect(native.recognizerBuilds).toBe(1)
})

it('releases the prior funasr-nano recognizer before rebuilding and recovers if a rebuild fails', () => {
  native.recognizerBuilds = 0
  native.lifecycle.length = 0
  native.configs.length = 0
  native.texts = []
  native.probeText = ''
  expect(() => createTranscriber(Object.assign(
    Config({ dataRoot: '/cache', modelFamily: 'funasr-nano', segmentSeconds: 20 }),
    { encoderAdaptor: '/ea', llm: '/llm', embedding: '/emb', tokenizerDir: '/tok', probeAudio: '/probe.wav', vad: '/vad', runCpuProbe: true },
  ))).toThrow('empty output')
  expect(native.lifecycle).toEqual(['build:1', 'free:1'])

  native.recognizerBuilds = 0
  native.lifecycle.length = 0
  native.speech = true
  const transcribe = createTranscriber(Object.assign(
    Config({ dataRoot: '/cache', modelFamily: 'funasr-nano', segmentSeconds: 20 }),
    { encoderAdaptor: '/ea', llm: '/llm', embedding: '/emb', tokenizerDir: '/tok', vad: '/vad' },
  ))
  native.texts = ['ok', '']
  expect(transcribe(wave(), 'zh').text).toBe('ok')
  // free:1 MUST occur strictly before build:2 so two ~1 GB models are never resident together.
  expect(native.lifecycle).toEqual(['build:1', 'free:1', 'build:2'])

  // If rebuilding throws after freeing the previous recognizer, a subsequent call safely rebuilds.
  native.failNextBuild = true
  expect(() => transcribe(wave(), 'en')).toThrow('simulated build failure')
  expect(native.lifecycle).toEqual(['build:1', 'free:1', 'build:2', 'free:2'])

  native.texts = ['recovered', '']
  expect(transcribe(wave(), 'en').text).toBe('recovered')
  expect(native.lifecycle).toEqual(['build:1', 'free:1', 'build:2', 'free:2', 'build:3'])
})

it('decodePcm16Le matches exact float32 scaling including negative min -32768 and odd byteOffset', () => {
  const input = [-32768, -1, 0, 1, 16384, 32767]
  const backing = new ArrayBuffer(1 + 44 + input.length * 2)
  // Odd byteOffset exercises unaligned Uint8Array views.
  const oddView = new Uint8Array(backing, 1, 44 + input.length * 2)
  const writer = new DataView(oddView.buffer, oddView.byteOffset + 44, input.length * 2)
  for (const [i, value] of input.entries()) writer.setInt16(i * 2, value, true)
  const decoded = decodePcm16Le(oddView)
  expect(decoded).toBeInstanceOf(Float32Array)
  expect(decoded.length).toBe(input.length)
  for (const [i, value] of input.entries()) {
    expect(decoded[i]).toBe(Math.fround(value / 32768))
  }
  expect(decoded[0]).toBe(-1)
})

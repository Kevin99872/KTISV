import type { ReactNode } from 'react'
import { REPO } from '../site'
import type { Content } from './zh'

const blob = (path: string) => `${REPO}/blob/main/${path}`

export const en: Content = {
  meta: {
    home: {
      title: 'KTISV: sing along and let Discord hear the full mix',
      description: 'An open-source vocal-removing mixer for YouTube songs. Strip the original singer, blend in your microphone, and send the mix to your headphones and Discord. Free for Windows 10 and 11.',
    },
    guide: {
      title: 'KTISV guide: from install to first song',
      description: 'Short videos for every step in KTISV: set up the virtual microphone, pick a song, remove vocals, connect Discord, use EQ and echo, lower monitoring latency, and fix common problems.',
    },
    download: {
      title: 'Download KTISV',
      description: 'Get the KTISV installer, the portable build for Windows, or the Android APK, with install steps and test status for each platform.',
    },
  },
  nav: {
    skip: 'Skip to main content',
    label: 'Main menu',
    home: 'Overview',
    guide: 'Guide',
    download: 'Download',
    source: 'GitHub',
    langLabel: '繁體中文',
  },
  hero: {
    title: ['Sing along,', 'and let Discord', 'hear the full mix'],
    lead: 'KTISV takes the original singer out of a song, puts your microphone in, and splits that one mix two ways: into your headphones, and into Discord or OBS.',
    primary: 'Download for Windows',
    secondary: 'See the guide',
    fine: 'Free and open source under MIT. Windows 10 and 11 (x64).',
  },
  stage: {
    label: 'How sound flows through KTISV, with audio you can try',
    music: 'Song',
    mic: 'Your microphone',
    phones: 'Your headphones',
    discord: 'Discord',
    listening: 'You are hearing this one',
    play: 'Play the demo',
    loading: 'Preparing…',
    stop: 'Stop',
    strip: 'Remove vocals',
    monitor: 'Hear yourself',
    echo: 'Echo',
    where: 'Choose which output to hear',
    note: 'The demo is synthesised in your browser. “Remove vocals” uses the same centre-cancelling method as KTISV’s real-time mode.',
    error: 'This browser cannot play the demo.',
    states: {
      idle: 'Press play, then switch outputs to compare what you and your friends hear.',
      phonesNoMonitor: 'You are not in your own headphones because “Hear yourself” is off. Discord still hears you.',
      phones: 'Your headphones carry the music and your own voice.',
      discord: 'Your friends hear the music and your voice, whether or not you monitor yourself.',
      strip: 'The original singer is gone.',
      full: 'The original singer is still there.',
    },
  },
  tour: {
    title: 'From picking a song to singing it',
    text: 'This is the real KTISV interface with sample songs and devices. The video is silent, and the captions carry the steps.',
    more: 'Watch each step in detail',
  },
  video: {
    chapters: 'Steps',
    play: 'Play video',
    subtitles: 'English',
    fallback: 'Your browser cannot play this video.',
  },
  separation: {
    title: 'Three ways to remove the singer',
    text: 'Use real-time mode to start singing right away. Let a model process the whole song when you want a cleaner backing track. Results are cached, so the second time is instant.',
    cols: ['', 'Real-time centre cancel', 'Demucs', 'Custom RoFormer'],
    rows: [
      ['Waiting time', 'None, adjust while it plays', 'A few minutes per song on CPU', 'About 5 to 10× real time with a GPU'],
      ['Vocal removal', 'Good. Centred vocals drop 27 dB', 'Very good', 'Very good. Backing SI-SDR 18.08 dB'],
      ['Keeping vocals', 'Fair', 'Very good', 'Not evaluated, trained for backing only'],
      ['Best for', 'Trying a song, older PCs', 'PCs without a dedicated GPU', 'PCs with a DirectX 12 GPU'],
    ],
    note: (<>Measured on the developer’s machine. The custom model was scored on 65 songs it never trained on. See the <a href={blob('docs/research/RESULTS.md')}>research report</a> (in Chinese) for methods and limits.</>) as ReactNode,
  },
  tune: {
    title: 'Fit the song to your voice',
    karaokeAlt: 'The Karaoke tab in KTISV, with vocal separation, song key, microphone and output controls',
    eqAlt: 'The Equalizer tab in KTISV, with separate parametric EQs and response curves for music and microphone',
    items: [
      { name: 'Key change', text: 'Move the song in semitones, up to an octave either way. Speed and your own voice stay the same.' },
      { name: 'Two equalizers', text: 'Separate EQs for music and microphone, up to 24 bands each. Type any frequency or Q.' },
      { name: 'Microphone echo', text: 'The classic karaoke knob. You and your friends hear the same effect.' },
      { name: 'Voice sync', text: 'Count 1 2 3 4 with your headphones. KTISV measures how late your voice is and corrects it.' },
      { name: 'Queue and lyrics', text: 'Search, paste a link or open a local file. Lyrics are found for you and scroll along.' },
      { name: 'Noise reduction', text: 'Cut mains hum and lower microphone hiss while you are not singing.' },
    ],
  },
  latency: {
    title: 'Hear yourself just 13 ms later',
    text: 'Late monitoring throws your voice off. On the developer’s machine, WASAPI exclusive mode cut it from 51.5 ms to 13.2 ms. In return, other apps cannot use those devices while it is on.',
    bars: [
      { name: 'Shared mode', ms: 51.5 },
      { name: 'Exclusive mode', ms: 13.2 },
    ],
    unit: 'ms',
    zones: [
      { to: 10, name: 'Unnoticeable' },
      { to: 20, name: 'Fine for singing' },
      { to: 30, name: 'Noticeable' },
      { to: 60, name: 'Disrupts singing' },
    ],
    note: 'Your numbers depend on your audio devices. KTISV shows the measured value and can find the lowest setting that does not drop audio.',
  },
  limits: {
    title: 'Before you download',
    items: [
      { name: 'Choruses may keep some vocals', text: 'It is most noticeable with harmonies and layered voices, in any language. Work on this continues.' },
      { name: 'Windows shows a warning', text: 'The installer has no commercial signature. On first run choose “More info”, then “Run anyway”.' },
      { name: 'Discord needs a virtual sound card', text: 'We suggest VB-CABLE, which is free for personal use. You can skip it if you only sing in your headphones.' },
      { name: 'Android is a smaller app', text: 'It plays local audio files only, with no YouTube, lyrics or key change, and cannot send sound to other apps.' },
    ],
  },
  open: {
    title: 'All the code is public',
    text: 'The interface is C# and Avalonia, the audio engine is Python, and they talk only over a local connection. Bug reports, better separation and real-hardware tests on Linux and macOS are all welcome.',
    links: [
      { name: 'Browse the source', text: 'The project on GitHub', href: REPO },
      { name: 'Report a problem', text: 'Include the log from the Settings tab to speed things up', href: `${REPO}/issues` },
      { name: 'Technical docs', text: 'How each feature works and is tested (in Chinese)', href: blob('KTISV/README.md') },
      { name: 'Research report', text: 'How the custom model was trained and scored (in Chinese)', href: blob('docs/research/RESULTS.md') },
    ],
    license: (<>KTISV’s code is under the <a href={blob('KTISV/LICENSE')}>MIT licence</a>. The bundled custom model is for academic and non-commercial use only, and FFmpeg is GPL v3. See the <a href={blob('NOTICE.md')}>third-party notices</a> (in Chinese).</>) as ReactNode,
  },
  guide: {
    title: 'Guide',
    lead: 'New here? The first four parts are enough to start singing. The videos are silent: follow the captions, or click a step in the list to jump to it.',
    toc: 'On this page',
    faqLink: 'Common problems',
    lessons: {
      setup: {
        title: 'First launch',
        text: 'Pick your devices and get sound running.',
        steps: [
          'To send sound to Discord, install VB-CABLE and restart first. Skip this if you only sing for yourself.',
          'On the Karaoke tab, choose your microphone, headphones and virtual microphone.',
          'The same headphones may be listed several times. Pick the WASAPI entry for the lowest latency.',
          'Press “Start audio”.',
        ],
        tip: 'VB-CABLE may take over as the Windows default output. Change it back to your headphones in Settings → System → Sound → Output.',
      },
      song: {
        title: 'Songs and lyrics',
        text: 'Keywords, links and local files all go in one box.',
        steps: [
          'On the YouTube tab, type a song name or paste a link. For a local file, press “Browse…”.',
          'Click a result to load it. Press “＋ Queue” to line songs up, and the next one starts by itself.',
          'Lyrics are found automatically and scroll along. If they are wrong, change the caption language or search again.',
        ],
        tip: 'Captions marked as auto-generated were transcribed by a machine and often contain mistakes.',
      },
      vocal: {
        title: 'Remove vocals and change key',
        text: 'Take the singer out, then move the song into your range.',
        steps: [
          'On the Karaoke tab, tick “Remove vocals”. The default real-time mode works at once.',
          'If drums or bass get thin, adjust “Keep lows” and “Keep highs”.',
          'For a cleaner result, switch the separation engine to Demucs or the custom model and reload the song.',
          'Too high? Press ♭ to go down a semitone. Too low? Press ♯. “Original” resets it.',
        ],
        tip: 'Beyond 5 semitones, drums and cymbals start to sound processed.',
      },
      discord: {
        title: 'Send it to Discord',
        text: 'KTISV feeds one end of the cable, and Discord listens at the other.',
        steps: [
          'In KTISV, set the virtual microphone to CABLE Input.',
          'In Discord, open Voice & Video and set the input device to CABLE Output.',
          'Turn off echo cancellation and noise suppression in Discord, or it will treat the music as noise.',
          'If friends say your voice is off the beat, press “Use suggestion” under “Voice sync”, or calibrate by counting 1 2 3 4.',
        ],
        tip: 'Not sure what they hear? Turn on “Monitor the signal sent to Discord” and listen for yourself.',
      },
      eq: {
        title: 'EQ and echo',
        text: 'Music and microphone have their own controls.',
        steps: [
          'On the Equalizer tab, drag the faders or start from Vocal, Telephone or Smile.',
          'Type a frequency or Q under any fader and press Enter.',
          'Back on the Karaoke tab, tick “Echo” and set its delay, repeats and level.',
        ],
        tip: 'If the echo sounds like a tin can, raise “Damping” to between 30% and 50%.',
      },
      latency: {
        title: 'Lower the monitoring delay',
        text: 'Exclusive mode helps most, then buffer size.',
        steps: [
          'On the Settings tab, turn on “WASAPI exclusive mode”.',
          'With your microphone and headphones selected, press “Start auto-tune”. Choppy sound during the test is normal.',
          'If the xrun count in the status bar keeps rising, go one step up in “Buffer size”.',
          'When it feels right, press “Save current settings” to restore them next time.',
        ],
        tip: 'Other apps stay silent in exclusive mode, including Discord’s own notification sounds. Turn it off when you need them.',
      },
    },
    tipLabel: 'Note',
    faqTitle: 'Common problems',
    faq: [
      { q: 'Discord cannot hear my song', a: 'Look at the virtual microphone meter in KTISV. If it moves, KTISV is fine, so check that Discord’s input device is CABLE Output. If it does not, set KTISV’s virtual microphone to CABLE Input.' },
      { q: 'The song cuts in and out for others', a: 'Discord’s echo cancellation and noise suppression are treating music as noise. Turn both off in Discord’s voice settings.' },
      { q: 'My headphones went silent, or others hear my browser', a: 'VB-CABLE became the Windows default output. Change it back to your headphones in Settings → System → Sound → Output.' },
      { q: 'The sound is distorted', a: 'Lower the master output first. If a meter shows its clipping light, pull that channel’s fader down too.' },
      { q: 'Audio stutters and xrun keeps rising', a: 'Go one step up in “Buffer size”. Key change makes this more likely, and returning to the original key removes that load.' },
      { q: 'I hear a loud squeal', a: 'You are probably on speakers. Turn off “Hear yourself” or put on headphones.' },
      { q: 'The app opens but the engine will not start', a: 'In the portable build, KTISV.exe must stay next to the engine-bin folder. If it still fails, attach the log from the Settings tab to a GitHub issue.' },
      { q: 'My settings were gone after a restart', a: 'Faders, EQ, separation and devices are kept only after you press “Save settings”. Language, appearance, buffer size and exclusive mode are remembered automatically.' },
      { q: 'Does it work with OBS and other apps?', a: 'Yes. In any app that lets you choose a microphone, pick CABLE Output as the input device.' },
    ],
    help: (<>Still stuck? <a href={`${REPO}/issues`}>Open an issue on GitHub</a> or read the <a href={blob('KTISV/README.md')}>full documentation</a> (in Chinese).</>) as ReactNode,
  },
  download: {
    title: 'Download KTISV',
    lead: 'Windows is the main platform. You do not need to install .NET or Python.',
    versionLabel: 'Version',
    dateLabel: 'Released',
    notes: 'Release notes and all files',
    files: {
      setup: { name: 'Windows installer', text: 'Installs for your account only. No administrator rights needed.' },
      portable: { name: 'Windows portable', text: 'Unzip and run KTISV.exe. Keep the engine-bin folder next to it.' },
      android: { name: 'Android APK', text: 'Android 7.0 or later. A standalone player with fewer features.' },
    },
    get: 'Download',
    checksum: 'Checksums (SHA-256)',
    checksumText: 'To check a file, run this in PowerShell and compare the result.',
    installTitle: 'Install steps',
    copy: 'Copy',
    copied: 'Copied',
    platforms: [
      {
        id: 'windows', name: 'Windows', status: 'Main development and test platform',
        steps: [
          'Run KTISV-Setup.exe, or unzip the portable build into a folder you can write to.',
          'When “Windows protected your PC” appears, choose “More info”, then “Run anyway”.',
          (<>To send sound to Discord, install <a href="https://vb-audio.com/Cable/">VB-CABLE</a>, restart, and set the Windows default output back to your headphones.</>),
        ],
        code: '',
      },
      {
        id: 'android', name: 'Android', status: 'Tested in an emulator only, not yet on a real phone',
        steps: [
          'Open the APK on your phone and allow installs from unknown sources.',
          'Allow microphone access and wear headphones.',
          'This version is signed with a test key. You will need to uninstall it before moving to a build with a release key.',
        ],
        code: '',
      },
      {
        id: 'linux', name: 'Linux', status: 'Written but not yet tested on real hardware. Build it yourself',
        steps: [
          'Needs PipeWire or PulseAudio. No driver required: KTISV creates the virtual microphone itself.',
          (<>Install the .NET 10 SDK and <a href="https://docs.astral.sh/uv/">uv</a>, then build from source.</>),
        ],
        code: `sudo apt install libportaudio2 pulseaudio-utils\ngit clone ${REPO}.git\ncd KTISV\nbash publish.sh`,
      },
      {
        id: 'macos', name: 'macOS', status: 'Written but not yet tested on real hardware. Build it yourself',
        steps: [
          (<>Sending sound to Discord needs <a href="https://existential.audio/blackhole/">BlackHole</a>.</>),
          (<>Install the .NET 10 SDK and <a href="https://docs.astral.sh/uv/">uv</a>, then build from source. Allow the microphone on first launch.</>),
        ],
        code: `brew install blackhole-2ch\ngit clone ${REPO}.git\ncd KTISV\nbash publish.sh`,
      },
      {
        id: 'ios', name: 'iOS / iPadOS', status: 'Written, with no ready-to-install file',
        steps: [
          (<>You need a Mac, Xcode and your own Apple developer account to sign it. See the <a href={`${REPO}#readme`}>project readme</a> (in Chinese).</>),
        ],
        code: '',
      },
    ],
    legal: 'When downloading or playing YouTube content, follow YouTube’s terms of service and your local copyright law.',
    next: 'Installed? See how to set it up',
  },
  footer: {
    text: 'One mix, two ways out.',
    license: 'Code under the MIT licence',
    disclaimer: 'KTISV is not affiliated with YouTube, Discord, OBS or VB-Audio.',
    links: 'Site links',
  },
}

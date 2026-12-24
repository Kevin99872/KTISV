import type { ReactNode } from 'react'
import { REPO } from '../site'

const blob = (path: string) => `${REPO}/blob/main/${path}`

export const zh = {
  meta: {
    home: {
      title: 'KTISV：一邊唱，讓 Discord 聽見完整的混音',
      description: '開源的 YouTube 人聲分離混音台。剝掉原唱、混進你的麥克風，同時送到你的耳機和 Discord。Windows 10 / 11 免費下載。',
    },
    guide: {
      title: 'KTISV 操作指引：從安裝到開唱',
      description: '用短片一步步看懂 KTISV：設定虛擬麥克風、選歌、剝離人聲、接到 Discord、EQ 與回音、降低耳返延遲，以及常見問題。',
    },
    download: {
      title: '下載 KTISV',
      description: '下載 KTISV 的 Windows 安裝檔、免安裝版與 Android APK，並查看各平台的安裝步驟與實測狀況。',
    },
  },
  nav: {
    skip: '跳到主要內容',
    label: '主選單',
    home: '介紹',
    guide: '操作指引',
    download: '下載',
    source: 'GitHub',
    langLabel: 'English',
  },
  hero: {
    title: ['一邊唱，', '讓 Discord 那頭', '聽見完整的混音'],
    lead: 'KTISV 拿掉歌曲裡的原唱，換成你的麥克風，再把同一份混音分成兩路：一路進你的耳機，一路進 Discord 或 OBS。',
    primary: '下載 Windows 版',
    secondary: '看操作指引',
    fine: 'MIT 開源，免費。Windows 10 / 11（x64）。',
  },
  stage: {
    label: 'KTISV 的訊號走向，可以試聽',
    music: '歌曲',
    mic: '你的麥克風',
    phones: '你的耳機',
    discord: 'Discord 那頭',
    listening: '正在聽這一路',
    play: '試聽示範',
    loading: '準備中…',
    stop: '停止',
    strip: '剝離人聲',
    monitor: '聆聽自己的聲音',
    echo: '回音',
    where: '選擇要聽哪一路',
    note: '示範音是瀏覽器即時合成的，「剝離人聲」用的是和 KTISV 即時模式相同的中央消除算法。',
    error: '這個瀏覽器無法播放示範音。',
    states: {
      idle: '按下試聽，再切換兩個出口，比較自己和對方聽到什麼。',
      phonesNoMonitor: '耳機裡沒有你的聲音，因為「聆聽自己的聲音」關著。Discord 那頭仍然聽得到你。',
      phones: '耳機裡有音樂，也有你自己的聲音。',
      discord: '對方聽到音樂加上你的聲音，不受你有沒有開監聽影響。',
      strip: '原唱已經拿掉。',
      full: '原唱還在。',
    },
  },
  tour: {
    title: '從選歌到開唱，看一遍就懂',
    text: '畫面是 KTISV 的實際介面，歌曲與裝置是示範資料。影片沒有聲音，步驟寫在字幕裡。',
    more: '每個步驟的詳細影片',
  },
  video: {
    chapters: '步驟',
    play: '播放影片',
    subtitles: '中文',
    fallback: '你的瀏覽器無法播放這支影片。',
  },
  separation: {
    title: '三種方式拿掉原唱',
    text: '想馬上唱就用即時模式。願意等它跑完整首，換來更乾淨的伴奏。處理過的歌有快取，第二次直接開。',
    cols: ['', '即時中央消除', 'Demucs', '自訓 RoFormer'],
    rows: [
      ['要等多久', '不用等，邊播邊調', 'CPU 約數分鐘一首', '有顯示卡時約 5 到 10 倍即時'],
      ['去人聲效果', '好。置中人聲壓下 27 dB', '很好', '很好。伴奏 SI-SDR 18.08 dB'],
      ['留下人聲', '普通', '很好', '未評估，模型只針對伴奏'],
      ['適合', '先試唱、電腦較舊', '沒有獨立顯示卡', '有支援 DirectX 12 的顯示卡'],
    ],
    note: (<>數字為開發機實測，自訓模型以 65 首未參與訓練的歌評估。測試方法與限制見<a href={blob('docs/research/RESULTS.md')}>研究報告</a>。</>) as ReactNode,
  },
  tune: {
    title: '把歌調成你唱得上去的樣子',
    karaokeAlt: 'KTISV 的卡拉 OK 設定分頁，可調整人聲分離、歌曲 Key、麥克風與兩路輸出',
    eqAlt: 'KTISV 的 EQ 調整分頁，影片與麥克風各有一組參數式 EQ 與響應曲線',
    items: [
      { name: '升降 key', text: '以半音為單位，上下各一個八度。只動音樂，速度與你的聲音都不變。' },
      { name: '兩組 EQ', text: '音樂與麥克風分開調，每組最多 24 段，頻率與 Q 都能直接打數字。' },
      { name: '麥克風回音', text: '卡拉 OK 機的那顆旋鈕。你和對方聽到的是同一份效果。' },
      { name: '對時校準', text: '跟著耳機念 1 2 3 4，程式量出你的歌聲慢了多少，再補回來。' },
      { name: '歌單與歌詞', text: '打關鍵字、貼網址或選本機檔案。歌詞自動抓取並跟著捲動。' },
      { name: '降噪', text: '切掉電源哼聲，沒出聲時壓低麥克風的嘶聲。' },
    ],
  },
  latency: {
    title: '聽見自己，只慢 13 毫秒',
    text: '耳返慢太多會打亂發聲。開啟 WASAPI 獨佔模式後，開發機上的耳返延遲從 51.5 毫秒降到 13.2 毫秒。代價是其他程式暫時不能用同一組裝置。',
    bars: [
      { name: '共享模式', ms: 51.5 },
      { name: '獨佔模式', ms: 13.2 },
    ],
    unit: '毫秒',
    zones: [
      { to: 10, name: '察覺不到' },
      { to: 20, name: '唱歌沒問題' },
      { to: 30, name: '明顯' },
      { to: 60, name: '會干擾發聲' },
    ],
    note: '實際數字取決於你的音效裝置。程式會顯示當下的實測值，也能自動找出不掉幀的最低設定。',
  },
  limits: {
    title: '下載前先知道',
    items: [
      { name: '副歌可能還有殘留人聲', text: '和聲與疊唱多的段落特別明顯，中英文歌都會。改善中。' },
      { name: 'Windows 會跳出警告', text: '安裝檔沒有商業簽章，第一次開啟要按「其他資訊」再按「仍要執行」。' },
      { name: '送進 Discord 需要虛擬音效卡', text: '建議安裝 VB-CABLE，個人使用免費。只在耳機裡唱就不需要。' },
      { name: 'Android 版是精簡版', text: '只播放本機音訊檔，沒有 YouTube、歌詞與升降 key，也不能把聲音送進其他 App。' },
    ],
  },
  open: {
    title: '程式碼全部公開',
    text: '介面用 C# 與 Avalonia，音訊引擎用 Python，兩者只透過本機連線溝通。歡迎回報問題、改進分離品質，或幫忙在 Linux 與 macOS 實機測試。',
    links: [
      { name: '瀏覽原始碼', text: 'GitHub 專案首頁', href: REPO },
      { name: '回報問題', text: '附上「其他設定」裡的記錄會更快找到原因', href: `${REPO}/issues` },
      { name: '技術文件', text: '每個功能的原理、取捨與測試方式', href: blob('KTISV/README.md') },
      { name: '研究報告', text: '自訓分離模型的過程與數據', href: blob('docs/research/RESULTS.md') },
    ],
    license: (<>KTISV 的程式碼採 <a href={blob('KTISV/LICENSE')}>MIT 授權</a>。內附的自訓分離模型僅限學術與非商業使用，FFmpeg 為 GPL v3，其餘見<a href={blob('NOTICE.md')}>第三方授權說明</a>。</>) as ReactNode,
  },
  guide: {
    title: '操作指引',
    lead: '第一次用，照順序看前四段就能開唱。影片沒有聲音，步驟在字幕與右側清單，點一下就跳到那一步。',
    toc: '本頁內容',
    faqLink: '常見問題',
    lessons: {
      setup: {
        title: '第一次開啟',
        text: '選好裝置，讓聲音先通。',
        steps: [
          '想把聲音送進 Discord，先安裝 VB-CABLE 並重新開機。只想自己唱可以略過。',
          '在「卡拉 OK 設定」選好麥克風、耳機與虛擬麥克風。',
          '同一支耳機可能出現好幾次，選有 WASAPI 字樣的那一個，延遲最低。',
          '按「啟動音訊」。',
        ],
        tip: '安裝 VB-CABLE 後，Windows 的預設輸出可能被改掉。請到「設定 → 系統 → 音效 → 輸出」改回你的耳機。',
      },
      song: {
        title: '選歌與歌詞',
        text: '關鍵字、網址、本機檔案都用同一個欄位。',
        steps: [
          '在「YouTube 搜尋」輸入歌名，或直接貼上網址。本機檔案按「瀏覽…」。',
          '點搜尋結果就會載入。按「＋ 歌單」排進歌單，播完自動接下一首。',
          '歌詞會自動尋找並跟著捲動。找錯了可以換字幕語言或按「重新尋找」。',
        ],
        tip: '標著「自動生成」的字幕是機器聽打的，斷句和用字常有錯。',
      },
      vocal: {
        title: '剝離人聲與升降 key',
        text: '先拿掉原唱，再把歌搬到你的音域。',
        steps: [
          '在「卡拉 OK 設定」勾選「剝離人聲」。預設的即時模式立刻生效。',
          '鼓或貝斯跟著變薄時，調整「保留低頻」與「保留高頻」。',
          '想要更乾淨，把分離引擎換成 Demucs 或自訓模型，再重新載入歌曲。',
          '唱不上去按 ♭ 降半音，太低按 ♯ 升半音。按「原調」還原。',
        ],
        tip: '升降超過 5 個半音後，鼓和鈸會開始聽得出處理痕跡。',
      },
      discord: {
        title: '送進 Discord',
        text: 'KTISV 送進線的一端，Discord 從另一端收。',
        steps: [
          'KTISV 的「虛擬麥克風」選 CABLE Input。',
          'Discord 的「語音與視訊 → 輸入裝置」選 CABLE Output。',
          '關閉 Discord 的回音消除與雜訊抑制，否則音樂會被當成噪音削掉。',
          '對方說歌聲和音樂沒對上，就在「DC 對時」按「套用建議起點」，或用念 1 2 3 4 的方式校準。',
        ],
        tip: '不確定對方聽到什麼時，打開「耳機改聽送給 Discord 的訊號」就能直接確認。',
      },
      eq: {
        title: 'EQ 與回音',
        text: '音樂和麥克風各有一組，互不影響。',
        steps: [
          '在「EQ 調整」拖動推桿，或先套用「人聲」、「電話」、「微笑曲線」。',
          '推桿下方可以直接輸入頻率與 Q，按 Enter 生效。',
          '回到「卡拉 OK 設定」勾選「回音」，再調時間、次數與音量。',
        ],
        tip: '回音聽起來像金屬罐時，把「高頻衰減」調到 30% 到 50%。',
      },
      latency: {
        title: '降低耳返延遲',
        text: '獨佔模式的效果最大，其次才是緩衝大小。',
        steps: [
          '在「其他設定」開啟「WASAPI 獨佔模式」。',
          '選好麥克風與耳機後，按「開始自動調校」。過程中聲音斷斷續續是正常的。',
          '狀態列的 xrun 一直增加時，把「緩衝大小」調大一級。',
          '調到滿意後按「儲存目前設定」，下次開啟會自動套回。',
        ],
        tip: '獨佔期間其他程式發不出聲音，包括 Discord 的提示音。要用時關掉就好。',
      },
    },
    tipLabel: '提醒',
    faqTitle: '常見問題',
    faq: [
      { q: 'Discord 那頭聽不到我的歌', a: '看 KTISV 的虛擬麥克風電平表。有在動，代表 KTISV 正常，請檢查 Discord 的輸入裝置是不是 CABLE Output。沒在動，請確認 KTISV 的「虛擬麥克風」選的是 CABLE Input。' },
      { q: '對方聽到的歌斷斷續續', a: 'Discord 的回音消除與雜訊抑制把音樂當成噪音了。到 Discord 的語音設定把兩個都關掉。' },
      { q: '我的耳機突然沒聲音，或對方聽得到我的瀏覽器', a: 'VB-CABLE 把 Windows 的預設輸出換成自己了。到「設定 → 系統 → 音效 → 輸出」改回你的耳機。' },
      { q: '聲音破掉', a: '先把「總輸出」拉低。如果某一路的電平表亮起削波指示，把那一路的推桿也往下拉。' },
      { q: '聲音卡頓，xrun 一直增加', a: '把「緩衝大小」調大一級。開著升降 key 時尤其需要，恢復原調就沒有這份負擔。' },
      { q: '開始嘯叫', a: '你可能正用喇叭播放。關掉「聆聽自己的聲音」，或改戴耳機。' },
      { q: '程式打得開，但顯示引擎啟動失敗', a: '免安裝版的 KTISV.exe 必須和 engine-bin 資料夾放在一起。仍然失敗時，把「其他設定」的記錄附到 GitHub 問題回報。' },
      { q: '重開後設定不見了', a: '推桿、EQ、分離與裝置選擇要按「儲存設定」才會記住。語言、外觀、緩衝大小與獨佔模式會自動記住。' },
      { q: '可以用在 OBS 或其他軟體嗎', a: '可以。任何能選麥克風的軟體，把輸入裝置選成 CABLE Output 就收得到。' },
    ],
    help: (<>還是沒解決？到 <a href={`${REPO}/issues`}>GitHub 回報問題</a>，或查看<a href={blob('KTISV/README.md')}>完整文件</a>。</>) as ReactNode,
  },
  download: {
    title: '下載 KTISV',
    lead: 'Windows 是主要開發平台。不需要另外安裝 .NET 或 Python。',
    versionLabel: '版本',
    dateLabel: '發佈日期',
    notes: '版本說明與所有檔案',
    files: {
      setup: { name: 'Windows 安裝檔', text: '裝在自己的帳號下，不需要系統管理員權限。' },
      portable: { name: 'Windows 免安裝版', text: '解壓縮後執行 KTISV.exe，旁邊的 engine-bin 資料夾要一起保留。' },
      android: { name: 'Android APK', text: 'Android 7.0 以上。功能較少的獨立播放器。' },
    },
    get: '下載',
    checksum: '校驗碼（SHA-256）',
    checksumText: '想確認檔案完整，在 PowerShell 執行下面的指令，比對輸出是否相同。',
    installTitle: '安裝步驟',
    copy: '複製',
    copied: '已複製',
    platforms: [
      {
        id: 'windows', name: 'Windows', status: '主要開發與測試平台',
        steps: [
          '執行 KTISV-Setup.exe，或把免安裝版解壓縮到可寫入的資料夾。',
          '出現「Windows 已保護您的電腦」時，按「其他資訊」再按「仍要執行」。',
          (<>要送聲音到 Discord，安裝 <a href="https://vb-audio.com/Cable/">VB-CABLE</a> 後重新開機，並把 Windows 預設輸出改回耳機。</>),
        ] as ReactNode[],
        code: '',
      },
      {
        id: 'android', name: 'Android', status: '只在模擬器測試過，尚未在實體手機驗證',
        steps: [
          '在手機上開啟 APK，依提示允許安裝未知的應用程式。',
          '允許麥克風權限，戴上耳機使用。',
          '這一版使用測試金鑰簽章。日後更換正式金鑰時，需要先解除安裝舊版。',
        ] as ReactNode[],
        code: '',
      },
      {
        id: 'linux', name: 'Linux', status: '程式已完成，尚未在實機驗證，需自行打包',
        steps: [
          '需要 PipeWire 或 PulseAudio。不需要驅動，KTISV 會自動建立虛擬麥克風。',
          (<>安裝 .NET 10 SDK 與 <a href="https://docs.astral.sh/uv/">uv</a>，取得原始碼後打包。</>),
        ] as ReactNode[],
        code: `sudo apt install libportaudio2 pulseaudio-utils\ngit clone ${REPO}.git\ncd KTISV\nbash publish.sh`,
      },
      {
        id: 'macos', name: 'macOS', status: '程式已完成，尚未在實機驗證，需自行打包',
        steps: [
          (<>送聲音到 Discord 需要 <a href="https://existential.audio/blackhole/">BlackHole</a>。</>),
          (<>安裝 .NET 10 SDK 與 <a href="https://docs.astral.sh/uv/">uv</a>，取得原始碼後打包。第一次啟動要允許麥克風。</>),
        ] as ReactNode[],
        code: `brew install blackhole-2ch\ngit clone ${REPO}.git\ncd KTISV\nbash publish.sh`,
      },
      {
        id: 'ios', name: 'iOS / iPadOS', status: '程式已寫好，沒有可直接安裝的檔案',
        steps: [
          (<>需要 Mac、Xcode 與你自己的 Apple 開發者帳號來簽章，步驟見<a href={`${REPO}#readme`}>專案說明</a>。</>),
        ] as ReactNode[],
        code: '',
      },
    ],
    legal: '下載與播放 YouTube 內容時，請遵守 YouTube 服務條款與當地著作權法規。',
    next: '裝好了，看怎麼設定',
  },
  footer: {
    text: '一份混音，分成兩路。',
    license: '程式碼採 MIT 授權',
    disclaimer: 'KTISV 與 YouTube、Discord、OBS、VB-Audio 沒有隸屬或合作關係。',
    links: '網站連結',
  },
}
export type Content = typeof zh

<div align="center">

<img src="docs/ktisv-logo.svg" width="112" alt="KTISV" />

# KTISV

**YouTube 人聲分離混音台**
一邊唱,一邊讓 Discord 那頭聽見完整的混音。

![平台](https://img.shields.io/badge/Windows-10%20%2F%2011-7C3AED?style=flat-square)
![前端](https://img.shields.io/badge/前端-Avalonia%2012%20%C2%B7%20net10.0-5331D0?style=flat-square)
![引擎](https://img.shields.io/badge/引擎-Python%203.12-22C7EE?style=flat-square&labelColor=5331D0)
![版本](https://img.shields.io/badge/版本-2.2.1-F4557E?style=flat-square&labelColor=5331D0)
![授權](https://img.shields.io/badge/授權-MIT-7C3AED?style=flat-square)

</div>

---

## 這是什麼

把 YouTube 上的歌抓下來、剝掉人聲、和你的麥克風混在一起,然後**分成兩路**送出:
一路給你的耳機(可以即時聽自己),一路灌進虛擬音效卡 —— Discord、OBS 或任何吃麥克風的
軟體,聽到的就是跟你耳機裡一樣的東西。

```
                 ┌─ 分離 ─┐  ┌ 變調 ┐  ┌ 影片 EQ ┐
  YouTube 音源 ──┤        ├─▶│      ├─▶│         ├─▶ 音樂推桿 ┬▶ ×送耳機 ┐
                 └────────┘  └──────┘  └─────────┘            │          │
                                                              └▶ ×送虛擬 ┼▶ 虛擬音效卡
  麥克風 ─▶ 麥克風 EQ ─▶ 回音(可選)─▶ 麥克風推桿 ─┬─▶ ×送虛擬 ─────────┘  (→ Discord)
                                                    │
                                                    └─▶ ×監聽(可勾選)───▶ 耳機
```

兩路走的都是本程式自己開的裝置,不依賴 Windows 的應用程式音訊路由 —— 所以耳返不會被
對方聽到兩份,系統音效也不會漏進去。

## 特色

| | |
|---|---|
| **零延遲人聲分離** | mid/side 相消,即時、無模型、可邊播邊調(實測把置中人聲壓下 27 dB) |
| **高品質離線分離** | 兩種:Demucs(CPU 版 PyTorch),或自訓的 RoFormer 模型(有 GPU 約 5~10 倍即時,附「精修」);整首跑完後有快取,第二次載入直接用 |
| **升 key / 降 key** | 相位聲碼器 + 重新取樣,音高誤差 < 2 音分、**速度誤差 0 ms**,而且只動音樂不動你的聲音 |
| **兩組參數式 EQ** | 影片一組、麥克風一組,頻率 / Q / 段數全可調(最多 24 段),兩端自動變 shelf |
| **麥克風回音** | 卡拉 OK 機那顆旋鈕:回音時間、重複次數、回音量、高頻衰減 |
| **耳返監聽** | 只送耳機、不進虛擬麥克風;UI 即時顯示實測延遲,開 WASAPI 獨佔可到 ~13 ms |
| **YouTube 搜尋與歌詞** | 直接打關鍵字選歌、貼網址、或選本機檔案;歌詞自動抓取與捲動 |
| **一個 App 就好** | 發佈產物自帶 .NET 與 Python 引擎,目標電腦什麼都不用裝 |

介面分四個分頁:**YouTube 搜尋**、**卡拉 OK 設定**、**EQ 調整**、**其他設定**;
首次啟動有設定精靈。介面支援繁體中文、簡體中文、英文、日文、韓文、西班牙文,切換後立即生效(引擎回報的例外訊息仍是中文)。
按「儲存設定」存下的推桿、EQ、效果、分離與裝置選擇,下次開啟時自動載回。

## 支援平台

| 平台 | 狀態 | 虛擬麥克風怎麼來 |
|---|---|---|
| **Windows 10 / 11**(x64) | ✅ 主要開發與實測平台 | KTISV 自帶「KTISV Virtual Mic」,開著軟體時才出現(元件 [usbip-win2](https://github.com/vadimgrn/usbip-win2) 選用,安裝檔可勾選,需要管理員一次) |
| **Linux**(PipeWire / PulseAudio) | 🧪 已實作,尚未在實機驗證 | **不需要驅動**。引擎啟動時用 `pactl` 自動建立「KTISV Virtual Speaker / Mic」 |
| **macOS**(Apple Silicon / Intel) | 🧪 已實作,尚未在實機驗證 | 安裝 [BlackHole](https://existential.audio/blackhole/)(`brew install blackhole-2ch`) |

| **Android**(7.0+) | 🧪 已實作,尚未在實機驗證 | **沒有虛擬麥克風**(系統不允許)。獨立運作:本機音訊檔 + 麥克風 → 耳機,引擎是行程內的 C#(`KTISV.Native`) |
| **iOS / iPadOS**(15+) | 🧪 程式已寫,**尚未編譯過**(只能在 macOS 建置) | 同 Android:不能送進其他 App,只送耳機 |

為什麼 Linux 和 macOS 沒有自己的驅動:Linux 的音訊伺服器本來就能在執行時建立虛擬裝置,
寫核心模組只會更脆弱;macOS 的虛擬音效卡必須是經過 Apple 簽章與公證的
AudioServerPlugIn,需要付費的開發者帳號,而 BlackHole 已經是成熟的開源解法。

**手機版是另一個形狀的產品,不是桌面版縮小**:手機沒有 Python、也不允許任何 App 建立虛擬音效卡,
所以它是獨立的卡拉 OK 播放器 —— 選本機音訊檔(可排成歌單)、剝掉人聲、戴耳機對著麥克風唱,
有 EQ、回音、耳返與電平表。**沒有**:YouTube 搜尋與下載、歌詞、神經網路分離(Demucs / RoFormer)、
升降 key、降噪、送進 Discord。這些指令在手機引擎裡一律明確回報「不支援」,不會默默失效。
即時分離是 mid/side 的零延遲演算法,與桌面版「即時」模式同一套。

各平台的差異:WASAPI 獨佔模式只有 Windows 有;YouTube 搜尋、分離、EQ、變調、回音、歌詞
全部相同。打包方式見下方「建置與發佈」。**Linux / macOS 版目前只在 Windows 上驗證過
程式能編譯、離線測試通過,實際出聲請在你的機器上確認。**

## 專案結構

```
KTISV/                  ← 版本庫根目錄
├─ KTISV/               C# / Avalonia 前端(見 KTISV/README.md,最詳盡的一份文件)
│  ├─ Views/            四個分頁的 XAML + 設定精靈
│  ├─ ViewModels/       MVVM 的 VM 層,所有對引擎的指令都從這裡送出
│  ├─ Services/         引擎行程管理、TCP 客戶端、參數批次送出、驅動安裝、在地化
│  ├─ Localizing/       XAML 的翻譯標記 {l:Tr '…'}
│  ├─ Controls/         自訂控制項(電平表、數值輸入框)
│  └─ Assets/ktisv.ico  應用程式圖示
├─ KTISV.Native/       手機版的行程內 C# 引擎:EQ、中央聲道分離、回音、混音、指令分派(純 C#,桌面也能測)
├─ KTISV.Native.Tests/  上面那個引擎的測試(主控台程式,`dotnet run`)
├─ KTISV.Android/       Android 專案:AudioRecord/AudioTrack 後端、MediaCodec 解碼器
├─ KTISV.iOS/           iOS 專案:AVAudioEngine 後端、AVAudioFile 解碼器(只能在 macOS 建置)
├─ KTISV.Mobile.Shared.props  手機專案共用:把 KTISV/ 的原始碼與 XAML 連結進來,不複製
├─ engine/              Python 即時音訊引擎 —— 執行期的本體
│  └─ ktisv_engine/
│     ├─ audio/         裝置列舉、串流開關、混音核心(engine.py 是心臟)、延遲校正
│     ├─ dsp/           EQ、變調、回音、延遲線、環形緩衝、分離、降噪、電平表
│     ├─ media/         YouTube 下載、ffmpeg 解碼、歌詞、Demucs / ONNX 分離
│     ├─ ipc.py         JSON-lines 伺服器
│     └─ session.py     指令分派 —— 前端看得到的所有指令都在這裡
├─ driver/              Windows 虛擬麥克風元件(usbip-win2)的下載與安裝腳本
├─ installer/           Inno Setup 打包 → KTISV-Setup.exe
├─ docs/                品牌資產(可縮放的圖示)
└─ publish.ps1          一鍵產出可散布的整包
```

前端啟動時自己把引擎行程拉起來、從 stdout 讀出埠號與 token 再連上 localhost TCP,
關閉時一併收掉 —— 你不需要手動啟動引擎。

## 安裝

安裝檔與壓縮檔由本機或 CI 打包產生(見下方「建置與發佈」)。所有版本目前都**沒有**用正式的
商業憑證簽章,各系統第一次開啟會有警告。

### Windows 10 / 11(x64)

1. 二選一:
   - **安裝檔** `KTISV-Setup.exe`:直接執行,裝在自己的帳號底下,不需要系統管理員權限。
   - **免安裝版** `KTISV-win-x64-portable.zip`:解壓縮到任一可寫入的資料夾,執行 `KTISV.exe`。
     旁邊的 `engine-bin\` 必須一起保留,少了它程式開得起來但沒有聲音。
2. 出現「Windows 已保護您的電腦」時按「其他資訊 → 仍要執行」(原因見 [SIGNING.md](SIGNING.md))。
3. **虛擬麥克風元件是選用的**,要讓 Discord / OBS 收到聲音才需要;只在自己電腦上唱可以取消勾選。
   要裝的話在 UAC 按「是」,USB 裝置會斷線一兩秒,裝完可能需要重新開機。
   免安裝版(或之後想補裝)在「其他設定 → 設定虛擬麥克風」安裝。
4. 接線:KTISV 的「虛擬麥克風」和 Discord / OBS 的輸入裝置都選 `KTISV Virtual Mic`(KTISV 那邊會自動選好,
   而且 KTISV 開著時才會出現);
   Windows 預設播放裝置維持你的耳機。Discord 語音設定裡**關掉回音消除與噪音抑制**。
   程式內的「使用說明」頁有 Discord 與 OBS 的逐步教學。

已經裝了 [VB-CABLE](https://www.vb-cable.com) 的話也能用:KTISV 選 `CABLE Input`,Discord / OBS 選 `CABLE Output`。

### Linux(x64;尚未在實機驗證)

```bash
sudo apt install libportaudio2 pulseaudio-utils      # Debian / Ubuntu
mkdir ktisv && tar -xzf KTISV-linux-x64.tar.gz -C ktisv
./ktisv/KTISV
```

不需要驅動:引擎啟動時用 `pactl` 建立「KTISV Virtual Speaker / Mic」(需要 PipeWire 或 PulseAudio)。

### macOS(Apple Silicon / Intel;尚未在實機驗證)

```bash
brew install blackhole-2ch                            # 虛擬音效卡,要送給 Discord 才需要
mkdir ktisv && tar -xzf KTISV-osx-arm64.tar.gz -C ktisv   # Intel 用 osx-x64
xattr -dr com.apple.quarantine ktisv                  # 未簽章、未公證,需解除隔離標記
./ktisv/KTISV
```

第一次啟動要允許麥克風。產物是一個資料夾,不是 `.app`。

### Android(7.0 以上;尚未在實機驗證)

1. 把 `KTISV-android.apk` 傳到手機點開,依系統提示允許「安裝未知的應用程式」。
2. 第一次開啟允許麥克風(Android 13 起另外詢問通知),**戴上耳機**使用。
3. 更新時新舊版必須是**同一把金鑰**簽的,否則系統會拒絕,只能先解除安裝(設定會一併清掉)。
   debug 簽章的 APK(本機建置,或 CI 沒設定 keystore 時)換一台建置機就換一把金鑰。

能做的事:播放本機音訊檔、歌單(播完自動下一首)、即時剝離人聲、EQ、回音、耳返。
**沒有** YouTube 搜尋、歌詞、升降 key、降噪,也**不能**把聲音送進 Discord 或其他 App。
歌單不會存檔,關掉 App 就清空。

### iOS / iPadOS(15 以上;尚未編譯或實機驗證)

沒有可以直接安裝的檔案:iOS 只能裝有簽章的 App,需要 **Mac、Xcode、.NET SDK 與你自己的
Apple 開發者帳號**,自行簽章建置:

```bash
dotnet workload install ios
dotnet build KTISV.iOS/KTISV.iOS.csproj -c Release -r ios-arm64 \
  -p:CodesignKey="Apple Development: <你的名稱> (<ID>)" \
  -p:CodesignProvision="<provisioning profile 名稱>" \
  -t:Run -p:_DeviceName=<裝置 UDID>
```

描述檔要涵蓋 `com.ktisv.app`(或改用你自己的 Bundle ID)。免費帳號簽的 App 幾天後就失效,
要重新安裝。CI 產出的 `KTISV-ios-simulator.zip` 只能在 Mac 的模擬器上跑。功能與限制同 Android。

完整的使用流程、每個旋鈕的作用與取捨,見 **[KTISV/README.md](KTISV/README.md)**;
給朋友看的白話版在 **[DC.md](DC.md)**。

## 開發

```bash
# 1. Python 引擎(建議用 uv,會自動抓對的 Python 版本並建立隔離環境)
cd engine && uv sync

# 2. 驗證引擎環境
uv run python -m ktisv_engine --selftest

# 3. 跑前端(會自動拉起引擎)
dotnet run --project KTISV/KTISV.csproj
```

環境釘在 Python 3.12/3.13(PyTorch 還沒有完整的 cp314 wheel),`engine/.venv` 會被前端
自動偵測到;放別處就設 `KTISV_PYTHON`。`imageio-ffmpeg` 自帶 ffmpeg,不需要另外安裝。

### 建置與發佈

```powershell
powershell -ExecutionPolicy Bypass -File publish.ps1              # 整包(exe + engine-bin\)
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1   # 安裝檔
```

`publish.ps1` 先用 PyInstaller 打包引擎,再把前端發佈成自包含的 `KTISV.exe`,並自動把
引擎帶進 `engine-bin\`。預設是**資料夾部署**而非單一檔案 —— 自解壓縮的單檔正是加殼器的
行為特徵,防毒誤判率高,而既然用安裝檔散布也沒好處(真的需要時加 `-SingleFile`)。

**各版本的產物**

| 產物 | 平台 | 怎麼產生 |
|---|---|---|
| `KTISV-Setup.exe` | Windows 安裝檔(免管理員) | `installer\build-installer.ps1` |
| `KTISV-win-x64-portable.zip` | Windows 免安裝版 | 跑完 `publish.ps1` 後把 `publish` 資料夾壓成 zip(內含 `LICENSE.txt` 與 `NOTICE.md`) |
| `KTISV-android.apk` | Android | `dotnet publish KTISV.Android/KTISV.Android.csproj -c Release` |
| `KTISV-linux-x64.tar.gz` | Linux x64 | 在 Linux 上跑 `bash publish.sh` |
| `KTISV-osx-arm64.tar.gz` / `KTISV-osx-x64.tar.gz` | macOS Apple Silicon / Intel | 在 macOS 上跑 `bash publish.sh` |

Python 引擎用 PyInstaller 打包,**不能跨平台**,所以 Linux 與 macOS 的版本只能在各自的
系統上產出。[`.github/workflows/release.yml`](.github/workflows/release.yml) 會在 GitHub
Actions 上同時打出全部版本:到 Actions 分頁手動執行,或推送 `v*` 標籤(例如 `v2.0.0`)
就會打包並建立 Release。這個流程還沒實際跑過。
CI 打包的引擎**不含**自訓模型(`engine/models/*.onnx` 不在版本庫裡);本機打包會帶上。

CI 的簽章全部讀 repo secrets,沒設就照常產出未簽章 / debug 簽章的版本:

| Secret | 用途 |
|---|---|
| `WINDOWS_PFX_BASE64`、`WINDOWS_PFX_PASSWORD` | Windows 程式碼簽章 |
| `ANDROID_KEYSTORE_BASE64`、`ANDROID_KEYSTORE_PASSWORD`、`ANDROID_KEY_ALIAS`、`ANDROID_KEY_PASSWORD` | Android 固定簽章(讓使用者能覆蓋更新)。keystore 請自行保管備份,遺失就無法再更新已安裝的 App |

推 `v1.2.3` 標籤時,Android 的版本名稱是 `1.2.3`、`versionCode` 是 `1002003`。

### 手機版

```bash
dotnet run --project KTISV.Native.Tests -c Release           # 引擎測試,任何平台都能跑
dotnet workload install android
dotnet build KTISV.Android/KTISV.Android.csproj -c Release   # 產出 APK
# iOS 要在 macOS 上:
dotnet workload install ios
dotnet build KTISV.iOS/KTISV.iOS.csproj -r iossimulator-arm64
```

架構:前端的 `MainWindowViewModel` 只認 `IEngineChannel`。桌面版的通道是「Python 子行程 + TCP」
(`DesktopEngineHost`),手機版是「行程內的 `NativeSession`」(`NativeEngineHost`),
指令名稱與回傳欄位對齊 `engine/ktisv_engine/session.py`,所以兩邊共用同一個 ViewModel。
手機專案把 `KTISV/` 的原始碼連結進來編譯,版面另外用 `Views/MobileMainView.axaml`(單欄、分頁在下方)。
各平台在啟動時用 `Platform.HostFactory` 註冊自己的音訊後端與解碼器,新增平台只要實作
`IAudioBackend` 與 `IMediaDecoder`。

### 測試

```bash
cd engine
python -m tests.test_dsp        # 離線 DSP —— 不開任何裝置,隨時可跑
python -m tests.test_settings   # 設定存檔與還原的往返 —— 不開任何裝置
python -m tests.test_platform   # 多平台:Linux 虛擬裝置(假 pactl)、macOS、資料夾位置
python -m tests.test_lyrics     # 歌詞格式解析與字幕語言挑選
python -m tests.test_youtube    # YouTube 抓取、快取與重試(假的 yt-dlp,不連網)
python -m tests.test_ipc        # 端對端:啟動真的引擎行程,走一輪所有指令
python -m tests.test_devices    # 實體裝置:真的開 WASAPI 串流(全程靜音)
python -m tests.test_loopback   # VB-CABLE 回送:驗證對端到底收到什麼
python -m tests.test_usbmic_live  # 內建虛擬麥克風:由另一個行程錄回來(沒裝元件會跳過)
python -m tests.test_latency    # 耳返延遲:拆解各段,掃描 block 大小與獨佔模式
```

前端用編譯期繫結(`AvaloniaUseCompiledBindingsByDefault`),繫結路徑打錯會在
`dotnet build` 就報錯 —— 建置通過本身就是一層驗證。

介面字串以中文原文當鍵:XAML 寫 `{l:Tr '麥克風'}`、C# 寫 `L.T("麥克風")` 或
`L.F("已加入 {0} 首", n)`,各語言放在 `KTISV/Services/Localization<語言>.cs`,鍵都一樣。
這兩種寫法不受編譯期檢查;少了某個語言時會退回英文,連英文都沒有就顯示中文原文。
要加新語言:多一個表,再到 `Localization.cs` 的 `Supported` 加一行。

## 文件

| 文件 | 內容 |
|---|---|
| **[KTISV/README.md](KTISV/README.md)** | 主要文件:完整安裝、每個功能的原理與取捨、疑難排解 |
| [DC.md](DC.md) | 給使用者的白話說明(發佈時貼在社群用) |
| [NOTICE.md](NOTICE.md) | 第三方元件與授權,以及散布時的義務(**Demucs 權重那節務必先讀**) |
| [SIGNING.md](SIGNING.md) | 程式碼簽章 |
| [driver/README.md](driver/README.md) | 為什麼一定要驅動、各方案比較、自帶驅動的作法 |

## 圖示與 UI 配色

<img src="docs/ktisv-logo.svg" width="72" align="left" hspace="16" vspace="4" alt="" />

圖示是一個單色的 K:**左邊的直柱是唯一的混音,兩條斜臂把它分成兩路,各通向一個點** ——
一個是你的耳機,一個是虛擬音效卡。兩個點分開,但拿到的是同一份混音,所以上下對稱;
整個程式在做的事,就是這張圖。

`KTISV/Assets/ktisv.ico` 是桌面版使用的應用程式圖示(16–256 px 多尺寸);Android 用 `KTISV.Android/Resources/` 下的自適應圖示(含 Android 13 主題圖示),iOS 用 `KTISV.iOS/Assets.xcassets/AppIcon.appiconset`;
[`docs/ktisv-logo.svg`](docs/ktisv-logo.svg) 是對應的可縮放版本,給文件與網頁用。

| | 色碼 | 用途 |
|---|---|---|
| 🟣 | `#5331D0` → `#7C3AED` | UI 與文件的主色 |
| 🔴 | `#F4557E` | 麥克風那一路 |
| 🔵 | `#22C7EE` | 送往虛擬音效卡(Discord)那一路 |

圖示本身刻意只用黑白兩色(`#0E0E11` / `#FFFFFF`),UI 配色不放進圖示裡。

## 授權

KTISV 本身以 [MIT](KTISV/LICENSE) 釋出。第三方元件的授權與散布義務整理在
[NOTICE.md](NOTICE.md)。Windows 安裝檔內附 [usbip-win2](https://github.com/vadimgrn/usbip-win2) 的原廠安裝檔(BSD-2-Clause)。
另外, **Demucs 的預訓練權重授權不明確**,目前刻意不隨安裝檔
散布,而是由使用者第一次分離時自行下載。**自訓 RoFormer 模型的權重僅限學術 / 非商業**(訓練資料含
CC BY-NC-SA 的 GTSinger),要商業散布請先移除 `engine/models/` 裡的模型。研究過程與數字見
[docs/research/](docs/research/RESULTS.md)。

> 下載與播放 YouTube 內容請遵守 YouTube 服務條款與當地著作權法規。這個工具本身不規避
> 任何存取限制,使用者需自行確認手上的內容有合法的使用權。

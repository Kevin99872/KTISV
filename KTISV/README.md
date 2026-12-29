# KTISV — YouTube 人聲分離混音台

抓 YouTube 音源 → 人聲/伴奏分離 → 分兩路輸出:一路給自己的耳機,一路合併麥克風後送進
Discord(或任何吃麥克風的軟體)。附升 key / 降 key、兩組參數式 EQ(影片一組、麥克風一組,
頻率 / Q / 段數都可調)、可選的麥克風回音、全路徑電平表,以及可勾選的自我監聽。

```
                 ┌─ 分離 ─┐  ┌ 變調 ┐  ┌ 影片 EQ ┐
  YouTube 音源 ──┤        ├─▶│      ├─▶│         ├─▶ 音樂推桿 ┬▶ ×送耳機 ┐
                 └────────┘  └──────┘  └─────────┘            │          │
                                                              └▶ ×送虛擬 ┼▶ 虛擬音效卡
  麥克風 ─▶ 麥克風 EQ ─▶ 回音(可選)─▶ 麥克風推桿 ─┬─▶ ×送虛擬 ─────────┘  (→ Discord)
                                                    │
                                                    └─▶ ×監聽(可勾選)───▶ 耳機
```

## 架構

| 層 | 技術 | 位置 |
|---|---|---|
| 介面 | C# / Avalonia 12(net10.0) | `KTISV/` |
| 音訊引擎 | Python(numpy / scipy / sounddevice) | `engine/` |
| 兩者之間 | localhost TCP,JSON-lines + token 認證 | `engine/ktisv_engine/ipc.py` |

前端啟動時會自己把 `python -m ktisv_engine` 拉起來、從 stdout 讀出埠號與 token 再連上去,
關閉時一併收掉。你不需要手動啟動引擎。

### 專案結構

```
KTISV/            C# 前端(Avalonia)。這個 README 在這裡
├─ Views/         各分頁的 XAML:YouTube 搜尋 / 卡拉 OK / EQ / 其他設定
├─ ViewModels/    MVVM 的 VM 層,所有對引擎的指令都從這裡送出
├─ Services/      引擎行程管理、TCP 客戶端、參數批次送出、驅動安裝
└─ Controls/      自訂控制項(電平表、數值輸入框)

engine/           Python 即時音訊引擎 —— 執行期的本體
├─ ktisv_engine/
│  ├─ audio/      裝置列舉、串流開關、混音核心(engine.py 是心臟)
│  ├─ dsp/        即時訊號處理:EQ、變調、回音、延遲線、分離、電平表
│  ├─ media/      YouTube 下載、ffmpeg 解碼、歌詞、Demucs 包裝
│  ├─ ipc.py      JSON-lines 伺服器
│  └─ session.py  指令分派 —— 前端看得到的所有指令都在這裡
└─ tests/         見下方「測試」

driver/           虛擬音效卡驅動(選用的內建安裝路徑)
installer/        安裝檔打包
publish.ps1       一鍵產出可散布的整包
```

---

## 安裝

### 1. Python 相依套件(必要)

推薦用 [uv](https://docs.astral.sh/uv/) —— 它會自動抓對的 Python 版本並建立隔離環境:

```bash
cd engine
uv sync
```

這會在 `engine/.venv` 建立一個釘在 Python 3.12 的環境(PyTorch 目前對 3.14 支援不完整,
釘在 3.12 才能把 Demucs 裝進同一個環境)。C# 前端會自動找到這個 `.venv`。

沒有 uv 也可以用傳統方式:

```bash
pip install -r engine/requirements.txt
```

裝好後驗證環境:

```bash
cd engine && uv run python -m ktisv_engine --selftest
```

`imageio-ffmpeg` 會附帶一份 ffmpeg,所以**不需要**另外安裝 ffmpeg。

### 1b. 產出可散布的整包(給別人用,不需要裝 Python / .NET)

一行搞定:

```bash
powershell -ExecutionPolicy Bypass -File publish.ps1
```

它會先用 PyInstaller 打包 Python 引擎,再把前端發佈成自包含的資料夾部署,並自動把引擎
帶進輸出的 `engine-bin\`。產物在:

```
KTISV\bin\Release\net10.0\win-x64\publish\
├─ KTISV.exe        ← 雙擊即可執行(.NET runtime 就在旁邊)
└─ engine-bin\      ← 內建的 Python 引擎;目標電腦不需要裝 Python
```

把整個 `publish\` 資料夾壓成 zip 就能給別人。對方解壓、雙擊 `KTISV.exe` 即可,
不需要 Python 也不需要 .NET。前端會**優先**使用 `engine-bin\` 裡的引擎,只有在開發樹
(沒有 engine-bin)才退回原始碼 + Python。

> 為什麼預設不是「單一個檔案」?自解壓縮的單一 exe 執行時要把內容解到暫存目錄再載入,
> 那是加殼器的行為特徵,防毒容易誤判;用安裝檔散布時單檔也沒有好處。真的需要時加
> `-SingleFile`。Python 引擎一律放在 `engine-bin\`。

> 打包版內建 **CPU 版** PyTorch 與 Demucs,不用另外安裝;權重在第一次分離時自行下載
> (見 `NOTICE.md`)。要用 GPU 加速的人,另外建一個裝了 CUDA 版 demucs 的環境,
> 設定環境變數 `KTISV_DEMUCS_PYTHON` 指向其 `python.exe`。

只想打包引擎(不發佈前端)的話,單獨跑 `engine\build.ps1` 即可,產物在
`engine\dist\ktisv-engine\`。

### 2. 虛擬音效卡(要送給 Discord 的話必要)

Windows 沒有內建「把程式輸出變成麥克風」的功能。KTISV 自己模擬一支 USB 麥克風「KTISV Virtual Mic」,
**開著軟體時才出現,關掉就消失**。它需要裝一次元件 usbip-win2(Microsoft 簽章,見 [driver/README.md](../driver/README.md)):
安裝檔可以勾選要不要裝,免安裝版或之後補裝在「其他設定 → 設定虛擬麥克風」。沒裝也能點歌、唱歌,
只是 Discord / OBS 收不到聲音。

自己裝了 [VB-CABLE](https://www.vb-cable.com) 也能用,下面括號裡是它的選法。

接線方式:

| 位置 | 選什麼 |
|---|---|
| KTISV → 「虛擬麥克風」 | **KTISV Virtual Mic**(VB-CABLE:`CABLE Input`) |
| Discord → 設定 → 語音與視訊 → 輸入裝置 | **KTISV Virtual Mic**(VB-CABLE:`CABLE Output`) |
| KTISV → 「耳機」 | 你真正的耳機 |
| KTISV → 「麥克風」 | 你真正的麥克風 |

> **用 VB-CABLE 的話,裝完一定要把 Windows 預設播放裝置改回耳機。**
> VB-CABLE 安裝後常常會把系統預設輸出搶成 `CABLE Input`。沒改回來的話,所有系統聲音
> (瀏覽器、遊戲、通知音)都會灌進這條線路讓對方聽到,而且你自己什麼都聽不到。
> 位置:設定 → 系統 → 音效 → 輸出。`test_loopback` 會檢查這一項。

> Discord 的**回音消除 / 噪音抑制**會把音樂當成噪音削掉,請在語音設定裡關掉它們,
> 否則對方聽到的歌會斷斷續續。

> 用 VB-CABLE 時,兩端取樣率要一致。在「音效 → 進階 → 裝置內容」把 `CABLE Input` 與 `CABLE Output`
> 的預設格式都設成 48000 Hz,和引擎一致,否則會破音或音調跑掉。

### Linux 與 macOS

> ⚠️ 這兩個平台的程式已完成,並在 Windows 上驗證過**能編譯、離線測試通過**;
> 但沒有在實機上聽過音訊。第一次使用請照下面的檢查清單走一遍,有問題請回報。

**共通**:在該平台的機器上打包,不能跨平台(PyInstaller 的限制):

```bash
bash publish.sh        # 產出 installer/Output/KTISV-<rid>.tar.gz
```

**Linux**

```bash
# Debian / Ubuntu;其他發行版套件名稱見 engine/build.sh 開頭
sudo apt install libportaudio2 pulseaudio-utils
```

* 需要 PipeWire(含 `pipewire-pulse`、`pipewire-alsa`)或 PulseAudio(含 `alsa-plugins` 的 pulse 外掛)。
  現代發行版預設都有。
* **不需要驅動、不需要 root。** 引擎啟動時用 `pactl` 建立 `KTISV Virtual Speaker`
  與 `KTISV Virtual Mic`(PipeWire 與 PulseAudio 都能用,登出後消失,下次啟動自動重建)。
* 接線:KTISV 的「虛擬麥克風」選 `KTISV Virtual Speaker`(會自動選好),
  Discord 的輸入選 `KTISV Virtual Mic`。
* 設定精靈有「建立虛擬麥克風」按鈕可手動重試;命令列:
  `ktisv-engine --virtual-device status|create|remove`。
  已經自己建好虛擬裝置的人可以設環境變數 `KTISV_NO_VIRTUAL=1` 關閉自動建立。
* 原理:PortAudio 在 Linux 走 ALSA,只看得到 `pulse` / `pipewire` 這種橋接裝置,看不到
  個別的喇叭與麥克風。所以裝置清單改由 `pactl` 列出,開串流時用 `PULSE_SINK` /
  `PULSE_SOURCE` 把橋接裝置導到指定的那一個(見 `engine/ktisv_engine/audio/pulse.py`)。

**macOS**

```bash
brew install blackhole-2ch
```

* 接線:KTISV 的「虛擬麥克風」選 `BlackHole 2ch`,Discord 的輸入也選 `BlackHole 2ch`。
  BlackHole 同一個裝置既是輸出也是輸入。
* 第一次啟動要允許麥克風權限。未簽章的 App 要到「系統設定 → 隱私權與安全性」按「仍要打開」。
* 不提供自己的驅動:macOS 的虛擬音效卡必須經過 Apple 簽章與公證。BlackHole 是 GPL-3.0,
  KTISV 不隨附、只偵測與引導安裝(見 `NOTICE.md`)。

**實機檢查清單(請在你的機器上跑)**

1. `engine/ktisv-engine --selftest` 全部 `[ok]`(Linux 缺 PortAudio 會在這裡報)。
2. 開 App → 設定精靈偵測到虛擬麥克風(Linux 會是「KTISV Virtual Devices」,macOS 是「BlackHole」)。
3. 載一首歌,耳機聽得到;Discord(或 `pavucontrol` / 「音訊 MIDI 設定」)看得到虛擬麥克風有訊號。
4. 切換耳機、重開 App,裝置與設定有回來。

### 3. Demucs 高品質分離

即時模式不需要任何模型。想要更乾淨的分離就在「分離引擎」選 Demucs —— `uv sync` 與
打包版都已內含 CPU 版的 PyTorch 與 Demucs,第一次分離時會自動下載模型權重。

CPU 分離一首歌要幾分鐘。要用 GPU 加速,另外建一個 3.12 的環境裝 CUDA 版:

```bash
py -3.12 -m venv engine/.venv-demucs
engine\.venv-demucs\Scripts\python -m pip install -r engine/requirements-demucs.txt
```

再把環境變數 `KTISV_DEMUCS_PYTHON` 指向那個 `python.exe`(**要設環境變數**:內建版本
可用時,不設的話一律走內建)。裝好後在 UI 上按「偵測」確認。

### 4. 執行

```bash
dotnet run --project KTISV/KTISV.csproj
```

---

## 使用流程

1. 右欄選好**耳機**、**虛擬麥克風**、以及中欄的**麥克風**,按「▶ 啟動音訊」。
2. 上方欄位輸入**歌名關鍵字**按 Enter,會列出候選清單,點一首就直接載入;
   也可以直接貼 YouTube 網址、或按「瀏覽…」選本機檔案。(輸入框會自動判斷是關鍵字、
   網址還是檔案路徑。)
3. 左欄勾「剝離人聲」或「剝離伴奏」。
4. 唱不上去就按 **♭ / ♯** 調 key —— 只動音樂,不動你的聲音。
5. 想先確認自己的聲音,勾「聆聽自己的聲音」—— 這只會送到耳機,不影響 Discord 那一路。
   想要卡拉 OK 那種尾音,在麥克風欄勾「回音」。
6. 用各路推桿調平衡。**若聽到破音,先把「總輸出」拉低,而不是把各路推桿拉高。**
7. 對方覺得你的歌聲跟音樂沒對上,調「DC 延遲」(或直接按「套用建議值」)。

各功能的細節與取捨在下面幾節;EQ 在獨立的「EQ 調整」分頁。

### 外觀

「其他設定」→「外觀」,改了立刻套用、下次開啟照舊:

- 主題(跟隨系統 / 深色 / 淺色)、六種強調色、深色模式的底色(石墨灰 / 純黑 / 午夜藍)
- 圓角、版面密度、介面縮放(90% ~ 125%)
- 長段說明收在各控制項旁的「?」按鈕裡,按下才顯示
- 「還原預設外觀」一鍵復原

顏色與尺寸集中在 `Services/AppTheme.cs`;畫面一律用 `{DynamicResource Ktisv.*}`,不要在 XAML 寫死色碼。

### 耳返(監聽自己)與延遲

「聆聽自己的聲音」是耳返:你的麥克風經過 EQ 與推桿後直接送回耳機,**不會**進虛擬麥克風,
所以對方不會聽到兩份你的聲音。這條路走的是本程式自己開的裝置,不需要 Windows 的
應用程式輸出路由。

耳返能不能用只看延遲。UI 會即時顯示實測值:

| 延遲 | 感受 |
|---|---|
| < 10 ms | 察覺不到 |
| 10–20 ms | 唱歌沒問題 |
| 20–30 ms | 明顯,講話會有點怪 |
| > 30 ms | 會干擾發聲 |

耳返延遲由四段組成:麥克風輸入緩衝 + 跨時脈環形緩衝 + 耳機輸出緩衝 + 限幅器前瞻
(一個 block)。麥克風路徑上其他的 DSP(EQ、回音、降噪)都是零延遲。環形緩衝會自動
修剪到只留一個 block 的餘裕。

剩下兩段由驅動與 WASAPI 模式決定,是延遲的大宗。**開「WASAPI 獨佔模式」是最有效的手段**,
在開發機上實測從 51.5 ms 降到 13.2 ms。代價是這些裝置會被本程式獨佔,其他程式(包含
Discord 自己的提示音)發不出聲音。不支援獨佔的裝置會自動退回共享模式並在 UI 顯示原因。

「緩衝大小」也會影響延遲,但不是越小越好 —— 太小會掉幀(xrun)。用
`python -m tests.test_latency` 可以掃出你這台機器上不掉幀的最低組合。

### 升 key / 降 key

半音為單位,上下各一個八度。**只動音樂,不動你的聲音** —— 目的是讓歌配合你的音域,
而不是把你的聲音改掉。速度完全不變。

單純重新取樣沒有用:放快 12% 音高確實升了兩個半音,但整首歌也快了 12%。所以拆成兩步 ——
相位聲碼器把訊號拉長 r 倍(音高不動),再以 r 倍速重新取樣縮回原長度(音高跟著 × r)。
兩步用同一個有理數,長度精確守恆。

| | |
|---|---|
| 音高誤差 | < 2 音分(人耳分辨的極限約 5–10 音分) |
| 速度誤差 | 0 ms |
| 延遲 | 約 41 ms,只加在音樂那一路 |
| CPU | 平均約 7% 的回呼預算,尖峰(FFT 那一幀)在 128 取樣下約 30% |

**原調時整條旁通** —— 沒有延遲也沒有 CPU 成本,所以不用時完全不必在意上面那些數字。

延遲不會影響對方聽到的對拍:音樂在耳機與虛擬麥克風兩路上延後同樣的量,你跟著晚唱,
兩者的相對關係不變,「DC 延遲」的建議值也不用改。但若你把緩衝開到最小(32 / 64 取樣)
又同時開變調,尖峰可能吃掉大半預算 —— 看狀態列的 xrun 數字,會跳就把緩衝調大一級。

超過 ±5 個半音之後相位聲碼器的假象會開始明顯,鼓和鈸最先聽得出來。

### 麥克風回音(ECHO)

卡拉 OK 機上那顆旋鈕,預設關閉 —— 唱歌好聽,講話會變得難聽懂。它接在麥克風 EQ 之後、
兩路分岔之前,所以你的耳返與對方聽到的是同一份效果。

| 參數 | 作用 |
|---|---|
| 回音時間 | 每一次重複相隔多久(20–1000 ms) |
| 重複次數 | 回授量。越高尾巴拖越長,90% 已經接近不會停 |
| 回音量 | 混進去多少。乾訊號不會被減弱,只是疊上去 |
| 高頻衰減 | 回授路徑上的低通。每次重複都比前一次暗一點,像真實空間;調 0 會變成金屬罐般的重複 |

回音不會增加耳返延遲 —— 原本的乾訊號照樣即時通過,疊上去的只是它自己的歷史。

### EQ

兩組獨立的參數式 EQ(影片 / 麥克風),預設各 10 段。每一段的**中心頻率**與 **Q** 都能直接
輸入(打完按 Enter 或點到別處才送出,可以寫「1.5k」這種寫法),也可以隨時**新增或刪除**
頻段,最多 24 段。

最左與最右那兩段會自動變成 shelf(從轉折點起整片抬升或壓低),中間各段是 peaking
(只動那一小塊)。Q 在 peaking 上代表頻寬,在 shelf 上代表轉折斜率。

預設集(人聲 / 電話 / 微笑曲線)存的是一條「頻率 → 增益」的曲線,套用時依每一段目前的
頻率取值,所以改過頻段配置之後仍然套得準。

增刪頻段時,留下來的頻段會把自己的濾波器狀態帶到新位置,只有新來的那一段從零開始 ——
所以可以邊播邊改,不會爆音。

**參數平滑。** 增益、頻率、Q 的變化都以約 25 ms 的時間常數平滑過渡(逼近期間每 64 個
取樣重算一次係數,收斂後回到整塊濾波,平常沒有額外成本)。拖推桿時不會出現「滋滋」的
拉鍊雜音;勾掉「啟用」也是先把增益淡出再旁通,不會爆一聲。實測把 125 Hz 推 +15 dB 的
瞬間,舊做法的波形轉折是穩態的 6 倍、停用時是上千倍,現在都和穩態同一個量級。

**自動防削波**(影片 EQ 預設開啟)。EQ 往上推多少,整體就自動壓低多少 —— 音色照樣改變,
但峰值不會因為 EQ 而變高。YouTube 音源本來就壓得接近滿格,微笑曲線兩端 +4 dB 就足以
削波。目前壓低的量會顯示在開關旁邊。

每組 EQ 上方有**合成響應曲線**,是引擎把所有頻段疊起來(含防削波)真正套用的形狀,
不是前端自己估的。

### 三個分離引擎的取捨

| | 即時中央消除 | Demucs | 自訓模型(RoFormer 學生) |
|---|---|---|---|
| 延遲 | 零,可即時調整參數 | 要先跑完整首歌(CPU 約數分鐘) | 要先跑完整首歌(有 GPU 約 5~10 倍即時;只有 CPU 約 0.5~1 倍即時) |
| 相依 | 無 | PyTorch(約 2 GB) | ONNX Runtime(Windows 內建 DirectML,任何 DX12 顯卡都能加速) |
| 去人聲品質 | 好 —— 實測把置中人聲壓下 27 dB,同時保住貝斯與大鼓 | 很好 | 很好 —— 在 65 首沒訓練過的歌上伴奏 SI-SDR 18.08 dB |
| 取人聲品質 | 普通 —— 只能把左右分離的樂器壓掉約 6 dB | 很好 | 未評估(模型針對「留下伴奏」訓練) |

**自訓模型**是 2530 萬參數的 Mel-Band RoFormer「學生」,由 228M 的老師蒸餾而來(研究過程與
全部數字見 [docs/research/RESULTS.md](../docs/research/RESULTS.md))。模型檔(172 MB)放在
`engine/models/ktisv-roformer.onnx`,**不進版本庫**;`build.ps1` 會把它帶進發佈包的
`engine-bin/models/`。使用者也可以把自己的 `.onnx` 放進資料夾下的 `models/`,同名時以後者為準。
有 GPU 時預設選它,沒有時排到最後。

> ⚠️ **授權:這個模型的權重只能用於學術與非商業用途。** 訓練資料含 GTSinger(CC BY-NC-SA 4.0)
> 與 JamendoMaxCaps(CC BY-SA 3.0),詳見 `NOTICE.md`。若要商業散布,請先移除它或重新訓練。

選這個引擎後勾「剝離人聲」,就只剩樂器。後面有兩個可調的後處理:

* **精修**(預設「自動」):把第一輪的人聲加回混音再推論一次,並做「區段去相關」把伴奏裡跟人聲
  同相的殘留扣掉。**推論時間 ×2**,所以「自動」只在真的跑在 GPU 上時才開。
* **人聲抑制**(預設 0%):再做一道 Wiener 遮罩把殘留的歌聲拿掉,強度越高殘留越少,但和人聲
  同頻段的樂器會變薄。實驗中疊在精修上反而兩者都變差,所以預設關閉。

兩者調整後都要重新載入歌曲才會套用。

**實測數字**(65 首沒參與訓練也沒拿來挑選的確認集,伴奏 SI-SDR):

| 流程 | 伴奏 SI-SDR | 嚴格分 |
|---|---|---|
| 舊出貨 | 17.25 | 29.49 |
| 現行(普通) | 17.83 | 30.33 |
| **現行 + 精修(有 GPU 的預設)** | **18.08** | **31.71** |

**速度**(180 秒的歌;i7-12700 + RTX 3070 Ti,Windows 10):

| 路徑 | 耗時 | 倍速 |
|---|---|---|
| GPU,精修關 | 18.1 s | 約 10× |
| GPU,精修開(自動預設) | 34.8 s | 約 5× |
| 只有 CPU,精修關 | — | 約 1× |
| 只有 CPU,精修開 | — | 約 0.5× |

每次引擎啟動有約 10 秒固定開銷(建立 GPU session 加自檢)。分離器會先在**子行程**試跑一遍
GPU 才真的用 —— 驅動壞掉時 DirectML 會直接當掉,那不是 Python 例外,在引擎行程裡發生整個
引擎就沒了。自檢沒過就退回 CPU。要強制裝置可設環境變數 `KTISV_ONNX_DEVICE=cpu` 或 `gpu`。

**建議設備**:支援 DirectX 12 的獨顯、顯存 6 GB 以上、16 GB RAM。只有 CPU 的話建議 4 核以上、
8 GB RAM,並把精修關掉。**以上只在一台機器上實測過**,其他顯卡與舊 CPU 為推估;
整合時另在一台 GeForce MX450(2 GB)筆電上驗證過「撐不住」的情況:8 秒片段在 DirectML 上超過
Windows 的 GPU 逾時(`887A0006`),GPU 自檢正確地把它擋下並退回 CPU,整條流程照樣跑完
(6 首 30 秒的確認集歌曲,精修平均 +1.1 dB),但每首 30 秒的歌要 30~75 秒,遠不及即時。入門級顯卡不要期待加速。

**已知限制**:沒有真實錄音的人耳驗證 —— 分數都是對照教師標籤或合成答案;
Mel-Band RoFormer 老師(228M)的權重不隨附,放進資料夾的 `models/` 才會出現在離線模式的選單。

模型的輸入是 `mixture`、輸出是 `vocals` 與 `accompaniment`,片段長度固定,取樣率寫在 ONNX 的
metadata 裡。

即時模式的原理是 mid/side 相消:主唱通常擺在正中央,`(L−R)` 就能把它消掉。代價是**所有**
置中的東西都會一起消失,所以用「保留低頻 / 保留高頻」把貝斯、大鼓、鈸這些置中樂器留下來。
硬左右分離的樂器則必然會少掉一半能量(−6 dB),這是這個演算法的固有代價,不是設定問題。
要乾淨的人聲軌就得用 Demucs。

---

## 測試

### 引擎(`engine/`)

```bash
cd engine
python -m tests.test_dsp        # 離線 DSP:環形緩衝、EQ、變調、回音、分離、混音路由
python -m tests.test_ipc        # 端對端:啟動真的引擎行程,走一輪所有指令
python -m tests.test_settings   # 設定存檔與還原的往返(不開任何裝置)
python -m tests.test_platform   # 多平台:Linux 虛擬裝置(假 pactl)、macOS、資料夾位置
python -m tests.test_lyrics     # 歌詞格式解析與字幕語言挑選
python -m tests.test_devices    # 實體裝置:真的開 WASAPI 串流(全程靜音)
python -m tests.test_loopback   # VB-CABLE 回送:從 CABLE Output 錄回來驗證對端收到什麼
python -m tests.test_latency    # 耳返延遲:拆解各段延遲,掃描 block 大小與獨佔模式
python -m tests.bench_performance   # 效能基準:即時負載、分離的時間與記憶體(--save / --compare 比較修改前後)
```

`test_dsp` 不開任何音訊裝置,所以隨時可以跑;它涵蓋每一個 DSP 元件,包括
「變調不改變速度」「增刪 EQ 頻段不爆音」「回音關閉後尾音清乾淨」這類
壞掉不會報錯、只會讓聲音悄悄變差的性質。

`test_devices` 沒有虛擬音效卡時會改用第二個實體輸出來驗證雙路架構。

`test_loopback` 是最接近真實情境的驗證:它只開虛擬音效卡那一路(所以你聽不到聲音),
把測試訊號送進 `CABLE Input`,再從 `CABLE Output`(也就是 Discord 要選的那個裝置)錄回來,
確認訊號有穿透、勾選框有生效、推桿刻度準確。沒裝 VB-CABLE 時會自動跳過。

### 前端(`KTISV/`)

```bash
dotnet build KTISV/KTISV.csproj
```

XAML 用編譯期繫結(`AvaloniaUseCompiledBindingsByDefault`),所以繫結路徑打錯
會**在建置時**就報錯,而不是執行時才變成空白畫面。建置通過本身就是一層驗證。

## 疑難排解

**「引擎啟動失敗」**
前端找不到 Python。設定環境變數 `KTISV_PYTHON` 指向你的 `python.exe`,或在 `engine/.venv`
建虛擬環境(會被自動偵測)。詳細錯誤在「記錄」分頁。

**Discord 那邊沒聲音**
確認 KTISV 的「虛擬麥克風」和 Discord 的輸入裝置都選 `KTISV Virtual Mic`
(用 VB-CABLE 則是 `CABLE Input` 與 `CABLE Output`)。看 KTISV 的「虛擬麥克風輸出」電平表有沒有在動 —— 有動就代表 KTISV 這側正常,
問題在 Discord 的設定。要更明確的話跑 `python -m tests.test_loopback`,它會直接告訴你
對端到底收到什麼。

**Discord 裡找不到 KTISV Virtual Mic**
KTISV 要開著它才會出現。剛裝好元件的話先重新開機;仍沒有就把 Discord 完全關閉再開。

**裝了 VB-CABLE 卻偵測不到**
到裝置管理員看「VB-Audio Virtual Cable」有沒有警告圖示。有的話重新開機,或在上面按右鍵停用再啟用。

**自己的耳機突然什麼都聽不到 / 對方聽得到我的瀏覽器聲音**
Windows 預設播放裝置被 VB-CABLE 搶走了。設定 → 系統 → 音效 → 輸出,改回你的耳機。
KTISV 走的是自己選的裝置,不受這個設定影響,所以改回來不會影響本程式運作。

**破音 / 爆音**
輸出端有限幅器,但輸入端過載救不回來。看哪一格電平表的削波指示(右側小方塊)在亮,
把該路的推桿拉下來。

**聲音卡頓、xrun 一直增加**
狀態列會顯示 CPU 佔用(相對於音訊 block 的時間預算)。超過 50% 就容易掉幀 ——
關掉 Demucs 分離改用即時模式,或關掉其他吃 CPU 的程式。

**開了變調之後才開始 xrun**
變調的成本是**尖峰**而非平均:大多數回呼不做事,輪到 FFT 的那一幀才一次算完。
128 取樣下那一幀約佔預算 30%,32 / 64 取樣下比例更高。把「緩衝大小」調大一級,
或改回原調(原調時整條旁通,零成本)。

**變調之後音樂聽起來悶悶的 / 鼓聲怪怪的**
相位聲碼器的固有假象,超過 ±5 個半音會開始明顯。這不是設定問題,
是這類演算法的代價 —— 盡量把調整幅度控制在 ±5 以內。

**回音聽起來像金屬罐**
「高頻衰減」調太低。真實空間的殘響每次反射都會損失高頻,調到 30–50% 才自然。

**EQ 的頻率或 Q 打了數字沒反應**
這兩個欄位是**離開欄位或按 Enter 才送出**的(逐字送出的話,想打「150」時
第一個字就會被夾成下限)。打完按 Enter,或點一下別的地方。

**回授嘯叫**
用喇叭而不是耳機時,關掉「聆聽自己的聲音」。

---

## 設定與快取

| 內容 | 位置 | 重開後會回來嗎 |
|---|---|---|
| 介面設定(語言、外觀、緩衝大小、獨佔模式、精靈狀態) | `%LOCALAPPDATA%\KTISV\ui-settings.json` ¹ | ✅ 會 |
| 引擎設定(推桿、EQ、效果、分離、裝置) | `%LOCALAPPDATA%\KTISV\settings.json` | ✅ 回到上次按「儲存設定」時的值 |
| 下載的音訊 | `%LOCALAPPDATA%\KTISV\cache\downloads\` | — |
| Demucs 分離結果 | `%LOCALAPPDATA%\KTISV\cache\stems\` | — |

¹ 這是 Windows 的位置。macOS 是 `~/Library/Application Support/KTISV/`,
Linux 是 `$XDG_DATA_HOME/KTISV/`(沒設就是 `~/.local/share/KTISV/`);環境變數 `KTISV_DATA_DIR` 可以改引擎的位置。

同一個網址第二次載入會直接用快取,不會重新下載或重跑 Demucs。快取可以隨時整個刪掉。

**要按「儲存設定」才會記住**,關閉程式時不會自動存。下次啟動時引擎自動套回,
包含推桿與開關、兩組 EQ、DC 對時、升降 key、回音、降噪、分離引擎與參數、裝置選擇。

* 裝置依**名稱**找回,插拔後編號改變也沒關係;找不到時使用自動挑的裝置。
* 「耳機改聽送給 Discord 的訊號」是校對用的暫時開關,不會跟著回來。
* 緩衝大小與獨佔模式不需要按儲存,改了就記住。
* 舊版存的檔案沒有裝置名稱與部分欄位,缺的項目維持預設;再按一次儲存即可補齊。

## 版權提醒

下載與播放 YouTube 內容請遵守 YouTube 服務條款與當地著作權法規。這個工具本身不規避任何
存取限制,使用者需自行確認手上的內容有合法的使用權。

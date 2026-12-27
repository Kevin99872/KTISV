# 原生虛擬麥克風:自製與免費方案研究

本文只查資料、讀原始碼,**沒有建置或安裝任何方案**。「未驗證」代表沒有官方來源佐證或沒有實機測過;工作量與市售憑證價格是估計值。
Windows 的 usbip-win2 / VB-CABLE 取捨已另有結論,這裡只補自製與其他選項。

## 一、比較表

| 平台 | 方案 | 需要裝驅動 | 授權 / 費用 | 工作量(估) | 判斷 |
|---|---|---|---|---|---|
| Linux | 現行 pactl(null-sink + remap-source) | 否 | 免費 | 修引號約 0.5 天 | **採用,先修** |
| Linux | `pw-loopback` 子行程(僅 PipeWire) | 否 | 免費 | 1–2 天 | 值得加為優先路徑 |
| Linux | libpipewire 原生節點 | 否 | libpipewire 為 MIT(未驗證) | 1–2 週 | 目前不需要 |
| Windows | 自製核心音訊驅動(SysVAD 為基礎) | 是 | 範例 MS-PL;EV 憑證每年費用 + 公司帳號 | 3–6 週(有驅動經驗);沒有經驗 2–3 個月以上 | 不建議 |
| Windows | Virtual-Audio-Driver | 是 | MIT | 整合與驗證約 1 週 | 值得做一次乾淨機器驗證 |
| Windows | AudioMirror | 是 | MIT;未完成、無簽章說明 | — | 不採用 |
| Windows | Scream | 是 | MS-PL;只有喇叭、沒有麥克風 | — | 不符需求 |
| macOS | 自製 AudioServerPlugIn(libASPL) | 是(使用者空間,非 kext) | MIT;Apple 年費 99 美元 | 2–3 週(含安裝包與簽章) | 中期選項 |
| macOS | Core Audio Taps + aggregate device | 否 | 免費;需 macOS 14.2+ | 試作 3–5 天 | 先做實驗,可行性未驗證 |
| macOS | BackgroundMusic | 是 | GPL-2.0+ | — | 不能併入 MIT 專案 |
| macOS | BlackHole(現行) | 是 | GPL-3.0;官方安裝檔保留所有權利 | 已完成 | 維持引導安裝 |

## 二、Linux

**結論:可以,而且現在的做法就是「不用任何驅動」的原生虛擬麥克風。** PipeWire 與 PulseAudio 的虛擬裝置是使用者權限的音訊圖節點。

### 引號問題的正確寫法

`pactl` 把多個參數用單一空白接成一個字串([pactl.c](https://raw.githubusercontent.com/pulseaudio/pulseaudio/master/src/utils/pactl.c),已讀原始碼),所以用 `subprocess` 傳陣列不會保護空白,**引號必須是字串本身的一部分,而且包住整個值**:

```python
f'sink_properties="device.description=\'{SINK_LABEL}\'"'
f'source_properties="device.description=\'{SOURCE_LABEL}\'"'
```

- PulseAudio [modargs.c](https://raw.githubusercontent.com/pulseaudio/pulseaudio/master/src/pulsecore/modargs.c):只有緊接 `=` 的引號有作用。現行寫法遇到第一個空白就截斷,接著解析失敗。
- PipeWire [module.c](https://raw.githubusercontent.com/PipeWire/pipewire/master/src/modules/module-protocol-pulse/module.c):同樣只認值開頭的引號;現行寫法會丟掉空白後的內容。
- 以上是讀原始碼推論,**未在真的伺服器上執行**。內層 `device.description='…'` 的解析也要實機確認。
- `engine/tests/test_platform.py` 的假 pactl 只剝單引號,改寫法後要一起改,否則標籤會殘留雙引號。

### 三種做法

1. **pactl(現行)**:PulseAudio 與 PipeWire 通用。模組在引擎結束後仍留著,要自己卸載。
2. **pw-loopback**:一個行程同時提供 sink 與 source,行程結束裝置就消失,不需清理。需要 `pw-loopback`(PipeWire 的工具套件);選項見[手冊](https://docs.pipewire.org/page_man_pw-loopback_1.html)。下列指令**未驗證**:
   ```bash
   pw-loopback \
     --capture-props='media.class=Audio/Sink node.name=ktisv_sink node.description="KTISV Virtual Speaker"' \
     --playback-props='media.class=Audio/Source node.name=ktisv_mic node.description="KTISV Virtual Mic"'
   ```
   官方 [loopback 模組文件](https://docs.pipewire.org/page_module_loopback.html)有用 `media.class` 建虛擬 sink / source 的設定範例,也可寫進 `~/.config/pipewire/pipewire.conf.d/` 永久生效。
3. **libpipewire 原生節點**:引擎直接成為一支麥克風,不需要中間的虛擬喇叭,延遲可能較低(未量測)。但 PortAudio 做不到,要另寫 C 擴充或綁定,而且 PulseAudio 系統仍要保留做法 1。

建議:修引號 → 偵測到 `pw-loopback` 時用做法 2,否則退回做法 1。

## 三、Windows:自製驅動

### 沒有「免驅動」的捷徑

本次沒有找到能讓一般程式在使用者模式直接註冊錄音端點的 Windows API(未驗證其不存在)。KTISV 現有的 `usbmic.py`(經 usbip-win2 模擬 USB 麥克風,套用系統內建的 USB 音訊驅動)已經是「裝置邏輯自己寫、核心元件用別人簽好的」做法,是成本最低的自製路線。

### 自己寫核心驅動要付出什麼

| 項目 | 內容 |
|---|---|
| 起點 | [SysVAD 範例](https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample/),授權 [MS-PL](https://raw.githubusercontent.com/microsoft/Windows-driver-samples/main/LICENSE)。它的擷取端只產生測試音,**把播放端接到麥克風端要自己寫** |
| 工具 | Visual Studio + WDK,另備一台測試機(開 test signing 需暫停 Secure Boot) |
| 註冊 | [Hardware Developer Program](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/hardware-program-register):需要 EV 憑證、Microsoft Entra ID 全域管理員、公司資料與有簽約權的法務聯絡人。實務上要有組織身分 |
| EV 憑證 | [可購買的 CA 清單](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-reqs)。價格依 CA 而定,約每年數百美元(估計,未查官方報價) |
| 簽章 | attestation 或 HLK/WHCP |
| 維護 | 核心程式出錯會藍屏,每次 Windows 大改版要回歸測試 |

### attestation 簽章對公開發行的限制

依[簽章選項](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/driver-signing-offerings)與[attestation 說明](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-attestation)(2026-04-14 版):

- Microsoft 把它標為**僅供測試情境**。
- 不能經 Windows Update 發給一般使用者。
- 不是 Windows 認證,沒有相容性保證。
- 只支援 Windows 10 桌面版以上;Windows Server 2016 起不接受。
- 同一份表格仍列 Windows 10 會信任 attestation 簽章,所以自帶安裝檔散布在技術上應可載入(未實測);但這不是 Microsoft 建議的發行方式,政策可能再收緊。
- 正式路線是 HLK 測試後送 WHCP,需要測試環境,工作量再增加數週(估)。

### 遺漏的免費選項

- **[Virtual-Audio-Driver](https://github.com/VirtualDrivers/Virtual-Audio-Driver)**(MIT,含虛擬喇叭與虛擬麥克風,Windows 10 1903+,x64 / ARM64)。README 說是 beta、需要 test signing;但[發佈頁](https://github.com/VirtualDrivers/Virtual-Audio-Driver/releases)的 25.7.14 標為「Signed」(SignPath)。**兩者矛盾**:要在開著 Secure Boot 的乾淨 Windows 上確認能否載入,通過才考慮採用。SignPath 簽章不等於 Microsoft 的驅動簽章。
- [AudioMirror](https://github.com/JannesP/AudioMirror)(MIT):作者自述未完成。
- [Scream](https://github.com/duncanthrax/scream)(MS-PL):只有播放裝置,且 Windows 11 安裝要關 Secure Boot。

## 四、macOS

### 自製 AudioServerPlugIn

- 使用者空間的 `.driver` 外掛,裝在 `/Library/Audio/Plug-Ins/HAL`(需管理員),Apple [官方範例](https://developer.apple.com/documentation/coreaudio/creating-an-audio-server-driver-plug-in)支援 macOS 12+,安裝後要求重開機。不需要 kext。
- [libASPL](https://github.com/gavv/libASPL):MIT,C++17 包裝層,附輸入與輸出裝置範例。**可以放進 MIT 專案**(保留其授權與 Apple 範例授權聲明)。迴路(喇叭 → 麥克風的緩衝)要自己寫。
- 簽章:Apple Developer Program [每年 99 美元](https://developer.apple.com/programs/);驅動用 Developer ID Application 簽、`.pkg` 安裝包另需 Developer ID Installer 憑證(後者未在本次來源查證),再送公證。沒有逐件審核費用(未驗證)。
- 好處:裝置可命名「KTISV Virtual Mic」、一鍵安裝、授權乾淨。

### Core Audio Taps

[官方說明](https://developer.apple.com/documentation/coreaudio/capturing-system-audio-with-core-audio-taps):tap 擷取行程的輸出,掛進 aggregate device 後像麥克風一樣讀取;要 `NSAudioCaptureUsageDescription` 與使用者授權。範例要求 macOS 14.2+。

可能的用法:tap KTISV 引擎自己的輸出,做成**公開的** aggregate device 讓 Discord 選。**未驗證**的地方:Discord / OBS 是否看得到並能從它錄音、程式結束後裝置是否消失、要送去哪個實體輸出、對回音的影響。先做小型試作再決定,別直接列入時程。

### 授權

- [BackgroundMusic](https://github.com/kyleneideck/BackgroundMusic):GPL-2.0 以上,併入會讓散布的組合受 GPL 約束。
- BlackHole:見 [linux-mac-build.md](linux-mac-build.md)。

## 五、建議路線

1. **現在**:修 Linux 引號與舊版 pactl 的名稱退路,在 Ubuntu 22.04(PulseAudio)與 24.04(PipeWire)實機驗證。
2. **短期**:Linux 加 `pw-loopback` 路徑。Windows 與 macOS 維持現行方案。
3. **中期**:花 1–2 天在乾淨 Windows 虛擬機驗證 Virtual-Audio-Driver;在 Mac 上試 Core Audio Taps。
4. **有預算與 Mac 之後**:用 libASPL 做 macOS 自有驅動,取代 BlackHole。
5. **不建議**:自製 Windows 核心驅動,除非專案有公司身分、EV 憑證預算與長期維護人力。

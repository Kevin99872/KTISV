# Linux / macOS 建置方案與可行性測試

測試環境:Windows 11,.NET SDK 10.0.402,uv 0.13.6。沒有 WSL 發行版、Docker 或 Mac。
測試對象:`08d9780` 加上測試當下工作區的未提交修改(複製到暫存目錄後建置;當時介面仍在修改中,定稿後應重跑)。

## 一、結論

- **可行。** 前端可編譯出四個 Unix RID;CI 曾在 Linux x64、macOS arm64、macOS x64 打包成功並發佈到 v2.0.0 Release。
- **還不能說「可用」。** 沒有任何一次在 Linux / macOS 實機或虛擬機上啟動介面、出聲或建立虛擬麥克風。
- **Linux 有一個很可能讓虛擬麥克風失效的問題**(第五節第 1 項),要先修。

## 二、測試結果

### 實測通過

| 項目 | 結果 |
|---|---|
| `dotnet publish -r linux-x64 --self-contained` | 通過,ELF x86-64,222 檔,108 MB(不含引擎) |
| `dotnet publish -r linux-arm64 --self-contained` | 通過,ELF aarch64,114 MB(不含引擎) |
| `dotnet publish -r osx-arm64 --self-contained` | 通過,Mach-O arm64,帶 code signature(非 Developer ID),118 MB,apphost 最低 12.0 |
| `dotnet publish -r osx-x64 --self-contained` | 通過,Mach-O x86-64,111 MB,其餘同上 |
| 原生函式庫 | Linux 有 Skia / HarfBuzz;macOS 另有 `libAvaloniaNative.dylib` |
| `KTISV.Native.Tests` | 57/57 通過(Windows 上執行) |
| 引擎測試 `test_platform`(假 pactl)、`test_settings`、`test_sos`、`test_lyrics`、`test_dsp`、`test_robustness`、`test_detection` | 通過(Windows 上執行,只代表邏輯) |
| `uv lock --check` | 通過 |
| 相依解析:linux x64 / arm64(manylinux 2.35)、macOS arm64 / x64、Python 3.12、只用 wheel | 四個都解得出來;Intel Mac 沒有 torch / demucs(設計如此) |
| CI 紀錄(公開 API) | run 51618565191 與 51616496697(`507514a` / `84a9a8b`,標籤 v2.0.0):三個 unix 工作皆 success,包含 `build.sh` 結尾的 `--selftest` |
| v2.0.0 Release 產物 | linux-x64 387 MB、osx-arm64 356 MB、osx-x64 143 MB |

### 實測失敗

| 項目 | 結果 |
|---|---|
| `test_ipc` | 2 項失敗:「可以拔除虛擬麥克風」「可以再建立虛擬麥克風」,訊息是虛擬麥克風正被另一個 KTISV 使用。走的是 Windows USB 麥克風路徑,研判是本機環境造成,關掉 KTISV 後應重測 |
| 模擬舊版 pactl(無 `--format=json`) | 建立流程回報成功,但裝置清單顯示 `ktisv_mic` / `ktisv_sink`,不是「KTISV Virtual Mic / Speaker」(第五節第 2 項) |
| CI run 51588340771(`a8a2779`) | osx-x64 打包失敗(exit 1);後續兩次已通過 |

### 沒測到

| 項目 | 原因 |
|---|---|
| Linux 上建置引擎、跑測試、無頭啟動 | 沒有 WSL 發行版或容器 |
| macOS 上任何執行 | 沒有 Mac |
| Unix 引擎打包(本機) | PyInstaller 不能跨平台 |
| 介面顯示、出聲、延遲、pactl / BlackHole 實際行為 | 需要實機 |
| 無頭啟動的握手(`KTISV_ENGINE port=…`) | CI 只跑 `--selftest`,沒有啟動伺服器 |
| 目前版本(2.1.0 + 未提交修改)的 Unix 引擎打包 | CI 只跑過 `507514a` 以前;本次沒有觸發 CI |
| AppImage、.deb、.app、.dmg、簽章、公證 | 尚未實作,缺 Linux / Mac 工具與 Apple 憑證 |
| `test_separator`、`bench_performance`、`test_youtube` | 避免長時間吃 CPU 或依賴外部網路 |
| `test_devices`、`test_loopback`、`test_latency` 等 | 需要開實際音訊裝置 |

## 三、Linux

### 相依套件

| 用途 | Debian / Ubuntu 套件 |
|---|---|
| 建置 | .NET SDK 10、uv、`libportaudio2`、`pulseaudio-utils` |
| 執行:音訊 | `libportaudio2`、`pulseaudio-utils` |
| 執行:ALSA 橋接(`pulse.py` 需要,README 未列) | `pipewire-alsa` 或 `libasound2-plugins` |
| 執行:Avalonia / .NET | `libx11-6`、`libice6`、`libsm6`、`libfontconfig1`、`libicu`、`libssl3` |

執行期清單中後兩列是依 Avalonia / .NET 的一般需求整理,要在乾淨系統上驗證。

### 建置

```bash
sudo apt install libportaudio2 pulseaudio-utils
bash publish.sh          # 產出 installer/Output/KTISV-linux-<arch>.tar.gz
```

- 建置機決定最低 glibc。維持 `ubuntu-22.04`(glibc 2.35)。
- arm64:相依解得出來、前端編得過,但 CI 沒有這個工作。要出貨就在 matrix 加 `ubuntu-22.04-arm`。

### 虛擬麥克風

`pactl load-module module-null-sink` 建虛擬喇叭,再用 `module-remap-source` 把它的 monitor 包成麥克風。不需要 root 或驅動,重開機或音訊伺服器重啟後由引擎重建。

### 產物格式

| 格式 | 建議 | 說明 |
|---|---|---|
| tar.gz | 保留 | 現有格式 |
| AppImage | 優先新增 | 單一檔案、跨發行版。`pactl` 仍需系統提供 |
| .deb | 其次 | 可用 `Depends:` 解決系統套件,這是它勝過 AppImage 的地方 |
| Flatpak | 暫緩 | 沙箱內呼叫 `pactl` 與建立模組要另外處理 |

AppImage 做法(接在 `publish.sh` 之後):

```bash
app=KTISV.AppDir
mkdir -p $app/usr/bin && cp -a "$pub/." $app/usr/bin/
cp docs/ktisv-logo-512.png $app/ktisv.png
printf '[Desktop Entry]\nType=Application\nName=KTISV\nExec=KTISV\nIcon=ktisv\nCategories=AudioVideo;Audio;\n' > $app/ktisv.desktop
printf '#!/bin/sh\nexec "$(dirname "$(readlink -f "$0")")/usr/bin/KTISV" "$@"\n' > $app/AppRun
chmod +x $app/AppRun $app/usr/bin/KTISV $app/usr/bin/engine-bin/ktisv-engine
ARCH=x86_64 ./appimagetool-x86_64.AppImage $app installer/Output/KTISV-x86_64.AppImage
```

- `appimagetool` 要從它的 GitHub Releases 取得;打包時預設還會下載 runtime,可用 `--runtime-file` 固定版本。
- FUSE 需求:本次查的 README 沒有提到,需在目標發行版實測。
- PortAudio 要不要包進 AppImage:先在沒裝 `libportaudio2` 的系統上確認打包版引擎能否載入。

.deb:把同一份檔案放到 `/opt/ktisv/`,附 `.desktop`、圖示與 `/usr/bin/ktisv` 連結,`Depends:` 用上表套件,以 `dpkg-deb --build --root-owner-group` 產生。

## 四、macOS

### 相依套件

- 建置:Xcode Command Line Tools、.NET SDK 10、uv。
- 執行:送聲音給 Discord 需要 BlackHole;首次使用要允許麥克風。ffmpeg 內附。
- 最低系統版本(依 `uv.lock` 的 wheel 標籤):**arm64 為 macOS 14.0**(onnxruntime、torch),**x64 為 13.0**(onnxruntime)。比 .NET 的 12.0 高,README 與 `Info.plist` 要照這個寫。

### 建置

```bash
bash publish.sh          # 產出 installer/Output/KTISV-osx-<arch>.tar.gz
```

arm64 與 x64 分開在各自架構的機器上打包(CI 用 `macos-15` 與 `macos-15-intel`)。不做 universal binary:Intel 版沒有 torch,兩邊內容不同。

### 虛擬麥克風:BlackHole 不能直接內嵌

- 原始碼是 GPL-3.0。
- **官方編譯好的安裝檔不是 GPL**:LICENSE 寫明版權屬 Existential Audio、保留所有權利,名稱與商標也保留。非 GPLv3 專案要另外取得授權(README 列有聯絡信箱,費用未公開)。
- 自行從原始碼改名建置:要履行 GPLv3 的原始碼提供義務,還得自己簽章與公證。

**建議維持現狀**:偵測 BlackHole,引導使用者執行 `brew install blackhole-2ch` 或到官網下載,裝完可能要重開機。要做到一鍵內嵌,先寫信取得書面授權。以上不是法律意見。
來源:<https://github.com/ExistentialAudio/BlackHole>、<https://raw.githubusercontent.com/ExistentialAudio/BlackHole/master/LICENSE>

### .app 與 .dmg

```
KTISV.app/Contents/
  Info.plist
  MacOS/            ← publish 資料夾全部(含 engine-bin/)
  Resources/ktisv.icns
```

`Info.plist` 必要項目:`CFBundleExecutable=KTISV`、`CFBundleName`、`CFBundleIdentifier=com.ktisv.app`、`CFBundlePackageType=APPL`、`CFBundleShortVersionString`、`CFBundleVersion`、`CFBundleIconFile`、`NSHighResolutionCapable`、`LSMinimumSystemVersion`(14.0 / 13.0)、**`NSMicrophoneUsageDescription`**(缺了無法取得麥克風權限)。

```bash
# 圖示:用 sips 由 docs/ktisv-logo-1024.png 產生各尺寸放進 ktisv.iconset,再
iconutil -c icns ktisv.iconset -o KTISV.app/Contents/Resources/ktisv.icns
mkdir dmg && cp -a KTISV.app dmg/ && ln -s /Applications dmg/Applications
hdiutil create -volname KTISV -srcfolder dmg -ov -format UDZO KTISV-osx-arm64.dmg
```

### 簽章與公證

需要付費的 Apple Developer Program(每年 99 美元)與「Developer ID Application」憑證。

1. 由內而外逐一簽署所有 Mach-O(含 `engine-bin` 內的 `.so` / `.dylib` 與 ffmpeg),最後簽 `.app`;不要用 `--deep`。
2. 用 `codesign --force --timestamp --options=runtime --entitlements KTISV.entitlements --sign "Developer ID Application: …"`。
3. entitlements:`com.apple.security.cs.allow-jit`(.NET 必要)、`com.apple.security.device.audio-input`;Python 引擎可能還需要 `allow-unsigned-executable-memory` 或 `disable-library-validation`,以實測為準。
4. `ditto -c -k --keepParent KTISV.app KTISV.zip` → `xcrun notarytool submit … --wait` → `xcrun stapler staple KTISV.app`。
5. 再做 .dmg,對 .dmg 公證並 staple。

風險(未實測):PyInstaller 的 `_internal` 放在 `Contents/MacOS` 底下,`codesign` 可能因資料夾結構報錯;屆時要調整配置,`EngineProcess` 的搜尋路徑也要跟著改。

沒有憑證時:可先出未公證的 .app,使用者執行 `xattr -dr com.apple.quarantine KTISV.app`。

來源:<https://docs.avaloniaui.net/docs/deployment/macos>、<https://developer.apple.com/programs/>

## 五、要處理的問題

1. **`pulse.py` 的裝置描述引號(依原始碼判讀,未實機執行)。**
   目前傳的是 `sink_properties=device.description='KTISV Virtual Speaker'`。
   - PulseAudio 的 [`modargs.c`](https://raw.githubusercontent.com/pulseaudio/pulseaudio/master/src/pulsecore/modargs.c):值不是以引號開頭時,遇空白就結束;接著的 `Virtual` 被當成鍵名,鍵名遇空白即解析失敗。**虛擬喇叭預期建立不起來。**
   - PipeWire 的 [`module.c`](https://raw.githubusercontent.com/PipeWire/pipewire/master/src/modules/module-protocol-pulse/module.c):同樣以空白截斷,但忽略剩餘字串,預期裝置建得起來、名稱被截斷。
   - 建議把整個值用雙引號包住:`sink_properties="device.description='KTISV Virtual Speaker'"`(source 同理)。現有假 pactl 測不出來,要用真的伺服器驗證。寫法細節與原生方案比較見 [virtual-mic-native.md](virtual-mic-native.md)。
2. **Ubuntu 22.04 的 pactl 15.99 沒有 `--format=json`**(該功能自 16 版起)。退路只拿得到內部名稱,介面顯示 `ktisv_mic`,使用者照教學找不到「KTISV Virtual Mic」。建議退路中對 `ktisv_sink` / `ktisv_mic` 套用固定顯示名稱,或解析非 JSON 的 `pactl list sinks`。
3. 設定精靈的「是必要元件,裝好並偵測到之後才能繼續」三個平台都顯示,但只有 Windows 會擋。
4. README 寫 CI 流程「還沒實際跑過」,已過時。
5. CI 打包的引擎不含 `engine/models/*.onnx`,功能與本機打包版不同。

## 六、建議順序

1. 修第五節 1、2。
2. CI 的 unix 工作加上:引擎測試、打包版無頭啟動並讀到握手行;Linux 另外啟動 PulseAudio 後執行 `ktisv-engine --virtual-device create`,檢查裝置名稱(可直接抓到第 1 項)。PipeWire 另測一次。
3. 實機或虛擬機驗證:Ubuntu 22.04、24.04(PipeWire)、一台 Apple Silicon Mac。
4. 加 AppImage 與 .deb。
5. 加未簽章的 .app / .dmg;取得 Apple 開發者帳號後接簽章與公證(憑證放 repo secrets)。
6. 需要內嵌 BlackHole 時再洽授權。

要在本機補測 Linux,需要使用者自行安裝 WSL 發行版(例如 `wsl --install -d Ubuntu-22.04`);WSL 可做建置、測試與 pactl 驗證,實際出聲仍以實機為準。

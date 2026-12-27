> **2026-12 起**:Windows 改用 VB-CABLE 作為必要元件(`fetch-driver.ps1` 下載、`install-vbcable.ps1` 安裝)。
> 下面關於 usbip-win2 的內容是舊方案,安裝檔不再附它。

# Windows 虛擬麥克風

> **這個資料夾只和 Windows 有關。** Linux 由引擎執行時用 `pactl` 建立虛擬裝置,macOS 請安裝 BlackHole ——
> 兩者的說明見根目錄 README 的「支援平台」。

KTISV 沒有它也能跑(耳機那一路完全正常),只是無法把混音送進 Discord。

## 怎麼運作

Windows 上「其他程式能選的麥克風」一定來自核心驅動,而開著 Secure Boot 的電腦只載入 Microsoft 簽過的
驅動。自己寫一支音訊驅動,沒有 EV 憑證與硬體開發者帳號就簽不了,裝得上去也載不起來。

所以這裡不自己寫驅動,核心那一層全部用現成、簽好的,KTISV 只在一般程式的層級模擬一支 USB 麥克風:

```
KTISV 引擎(usbmic.py)──USB/IP,只走 127.0.0.1──▶ usbip-win2(Microsoft 簽章)
                                                      │ 接成一支 USB 裝置
                                                      ▼
                              Windows 內建的 USB 音效驅動 ──▶ Discord 看到「KTISV Virtual Mic」
```

* 元件只要裝一次(需要系統管理員)。之後引擎每次啟動自己接上,不需要管理員。
* **KTISV 關掉,麥克風就會消失**,Discord 會暫時退回預設麥克風;再開 KTISV 就會回來。
* 序號固定,Windows 每次都認成同一支。
* 格式固定 48 kHz、16 位元、立體聲。

## 檔案

| 檔案 | 用途 |
|---|---|
| `fetch-driver.ps1` | 打包前下載 usbip-win2 安裝檔,並核對 SHA256 |
| `install-driver.ps1` | 以系統管理員安裝 / 移除;結束碼見檔案開頭 |
| `LICENSE-usbip-win2.txt` | usbip-win2 的授權(BSD-2-Clause) |
| `USBip-0.9.8.1-x64.exe` | 元件安裝檔,不進版本庫 |

```powershell
# 打包前下載元件
powershell -ExecutionPolicy Bypass -File driver\fetch-driver.ps1

# 只檢查,不需要管理員、不改任何東西
powershell -ExecutionPolicy Bypass -File driver\install-driver.ps1 -CheckOnly

# 安裝 / 移除(系統管理員)
powershell -ExecutionPolicy Bypass -File driver\install-driver.ps1
powershell -ExecutionPolicy Bypass -File driver\install-driver.ps1 -Uninstall
```

在 `engine/` 執行測試:

* `python -m tests.test_usbmic`:離線測試,用假的驅動端,不需要安裝元件。
* `python -m tests.test_usbmic_live`:實機測試,真的接上 Windows,再由另一個行程錄回來逐段比對。
  **動到 USB 描述元或換元件版本時一定要跑** —— 離線測試看不出 Windows 對聲音動了什麼手腳。

## 為什麼宣告成「線路輸入」而不是麥克風

Windows 11 會對每一支 USB 麥克風自動套上人聲降噪(VocaEffectPack)。宣告成麥克風時,我們送出的資料
完全正確,Discord 那頭的伴奏卻在一秒內被消成靜音。宣告成線路輸入就不會被處理,也不會搶走預設麥克風。
代價只有名稱:Windows 顯示的是「線路 (KTISV Virtual Mic)」。

## 換版本前要知道的事

版本與 SHA256 釘在 `fetch-driver.ps1`、`install-driver.ps1`、`installer/KTISV.iss` 三處,要一起改。

| 問題 | 處理 |
|---|---|
| [issue 209](https://github.com/vadimgrn/usbip-win2/issues/209):0.9.8.1 的 zero-copy 接收有藍屏回報 | 一律用 `--receive-mode low-latency` |
| [issue 200](https://github.com/vadimgrn/usbip-win2/issues/200):錄音位置算錯,錄出 0 秒的檔案 | 起始影格用跟驅動相同的系統時鐘回報 |
| [issue 215](https://github.com/vadimgrn/usbip-win2/issues/215):關機排程有時在開機後拔掉裝置 | 引擎發現掉線會自動接回 |
| 0.9.7.8 會造成記憶體損壞 | 最低版本設為 0.9.8.1 |

USB 廠商 / 產品編號目前借用 Linux USB gadget 的「Audio Gadget」(1D6B:0101)。Windows 依類別載入驅動,
與編號無關;要正式一點可以到 [pid.codes](https://pid.codes/) 申請開源專案專用的編號。

## 其他選擇

| 方案 | 能否內附 | 備註 |
|---|---|---|
| **VB-CABLE** | ✅ 有條件(標明來源與捐贈制) | **目前的必要元件**,見 `install-vbcable.ps1` |
| **VoiceMeeter** | ❌ 同上 | 功能多但較重 |
| **VAC** | ❌ 需 OEM 授權 | 付費 |
| Virtual Audio Driver | ✅ MIT | 2.0.0 內附過。沒有 Microsoft 核心簽章,開著 Secure Boot 載不起來,已移除 |

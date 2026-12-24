# 重錄操作影片與截圖

這個小工具載入 KTISV 真正的介面(XAML、ViewModel、控制項),接上一個假的音訊引擎,
照腳本操作並離線算圖,輸出到 `website/public/media/`,再更新 `website/src/content/videos.json`。
介面改版後重跑一次就好,不用真的開程式錄螢幕。

需要:.NET 10 SDK、PowerShell 7、NVIDIA 顯示卡(編碼用 `h264_nvenc`)、ffmpeg
(預設用 `engine/.venv` 裡 imageio-ffmpeg 附的那一份,找不到就用 PATH 上的)。

```powershell
# 全部重錄(約半小時)
website/tools/capture/capture.ps1

# 只錄一部分
website/tools/capture/capture.ps1 -Only eq,shots

# 試跑:不輸出影片,每兩秒存一張小圖到 %TEMP%\ktisv-capture\stills
website/tools/capture/capture.ps1 -Only eq -Lang zh -DryRun

# 原始碼正在改的時候,先匯出一份固定的版本再錄
git archive HEAD KTISV KTISV.Native KTISV.Mobile.Shared.props -o snapshot.tar
website/tools/capture/capture.ps1 -Source <解開的資料夾>
```

| 檔案 | 內容 |
| --- | --- |
| `Scripts.cs` | 每支影片的步驟、字幕與章節 |
| `DemoData.cs` | 示範歌曲、歌詞、裝置名稱(全部虛構) |
| `FakeEngine.cs` | 假引擎,指令與欄位對齊 `engine/ktisv_engine/session.py` |
| `Recorder.cs` | 游標、鏡頭、影格與字幕時間 |

幾件要注意的事:

- 不會動到你自己的設定。`AppPaths.cs` 取代了 KTISV 的同名檔案,設定一律寫到暫存資料夾。
- 不開音訊裝置、不連網路。延遲數字是示範值,不是在你的電腦上量的。
- 腳本用介面上的中文原文找按鈕。改了按鈕文字,這裡也要跟著改;找不到時會存下當時的畫面。
- 中英文的時間軸必須一致,網站只存一份章節。所有動作的長度都固定,不要讓它隨文字長度改變。
- 引擎新增了介面會用到的指令時,要在 `FakeEngine.cs` 補上。

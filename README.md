# VRAM Pulse

**下載**：到 [Releases](https://github.com/asemia/vram-pulse/releases/latest) 下載 exe，雙擊就能用（Windows 10／11，免安裝）。

即時監控顯示卡記憶體（VRAM）的 Windows 桌面程式，重點放在本機 AI 模型：看得到誰載入了模型、占了多少、什麼時候釋放，也能直接卸載。

![主畫面](docs/screenshot.png)

## 怎麼用

直接執行 `dist\VRAMPulse.exe`。單一檔案、約 100 KB，不用安裝，也不用另外裝執行環境（用的是 Windows 10／11 內建的 .NET Framework 4.8）。可以把這個 exe 複製到任何地方。

## 功能

| 區塊 | 內容 |
|---|---|
| 顯示記憶體 | 已用／總量、百分比、可用量、共用記憶體、本次最高值。超過 70% 變橘色，超過警示門檻變紅色 |
| GPU 狀態 | 使用率、溫度、功耗（含上限）、風扇轉速（NVIDIA 顯示卡） |
| 即時趨勢 | VRAM 與 GPU 使用率曲線，可切換最近 1／5／15 分鐘；載入（▲）和釋放（▼）事件會標在圖上 |
| AI 模型與服務 | 自動偵測 Ollama、ComfyUI、LM Studio，列出已載入的模型和各自占用的 VRAM，可單獨卸載 |
| 占用 VRAM 的程序 | 每個程序的專用顯示記憶體，AI 相關的（Python、Ollama、llama.cpp、ComfyUI、Whisper 等）排最上面並標示，可直接結束程序 |
| 事件紀錄 | 程序的 VRAM 一次變化超過 300 MB（可調）就記一筆載入或釋放；所有操作的結果和前後 VRAM 變化也會記錄 |
| 一鍵釋放模型 | 一次卸載 Ollama、ComfyUI、LM Studio 的全部模型（不會關掉那些程式） |
| 系統匣 | 圖示直接顯示 VRAM 百分比；按關閉會縮到系統匣繼續監控；超過門檻跳通知 |
| 設定 | 更新間隔、警示門檻、事件門檻、開機自動啟動、三個 AI 服務的位址 |

### 各 AI 服務支援的操作

| 服務 | 偵測 | 載入 | 卸載 | 做法 |
|---|---|---|---|---|
| Ollama | 已載入的模型、VRAM、GPU／CPU 比例、多久後自動卸載 | 可以（按「載入…」選已下載的模型） | 可以 | 官方 API：`/api/ps`、`/api/tags`、`/api/generate`（`keep_alive: 0`） |
| ComfyUI | 是否執行中、PyTorch 保留的 VRAM | 在 ComfyUI 裡跑工作流程時自動載入 | 可以 | `/system_stats`、`/free` |
| LM Studio | 已載入的模型 | 在 LM Studio 裡操作 | 可以 | `/api/v0/models`；卸載靠 LM Studio 附的 `lms` 指令，而且要先在 LM Studio 開啟本機伺服器 |
| 其他（llama.cpp、KoboldCpp、Whisper、任何 Python 腳本…） | 從程序清單看占用量 | — | 按「結束」關掉程序 | |

## 數字從哪裡來

- **整張顯示卡的用量**：NVIDIA 用 NVML（`nvml.dll`，跟 `nvidia-smi` 同一個來源，數字會一致）；AMD／Intel 用 DXGI 加 Windows 效能計數器，這時沒有溫度、功耗、風扇。
- **每個程序的用量**：Windows 的「GPU Process Memory」效能計數器，跟工作管理員「詳細資料」的「專用 GPU 記憶體」同一個來源。在 Windows 上 `nvidia-smi` 的每程序用量都是 N/A，所以要走這條路。
- 兩個來源算法不同：各程序加起來通常會比上方的總用量多幾百 MB（Windows 把已預留但還沒實際使用的部分也算進去）。判斷模型放不放得下，看上方的總用量。

## 已知限制

- 結束以系統管理員身分執行的程式時會失敗，除非 VRAM Pulse 自己也用系統管理員身分執行。
- `dwm.exe`、`explorer.exe`、`csrss.exe` 等系統程序不提供「結束」按鈕。
- 沒有 NVIDIA 顯示卡時，GPU 使用率、溫度、功耗、風扇會顯示「—」。
- 設定存在 `%APPDATA%\VRAMPulse\settings.json`，錯誤紀錄在同一個資料夾的 `error.log`。

## 從原始碼編譯

雙擊 `build.bat`。只用 Windows 內建的 C# 編譯器（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`），不需要安裝 Visual Studio、.NET SDK 或任何套件，也不用連網。因為是內建的舊版編譯器，原始碼只用到 C# 5 的語法。

```
build.bat            編譯腳本
src\
  Program.cs         進入點、單一執行個體、測試用參數
  MainWindow.xaml    介面版面與樣式（編進 exe，執行時載入）
  MainWindow.cs      介面邏輯、按鈕動作、設定面板
  HistoryChart.cs    趨勢圖（自己畫的）
  Tray.cs            系統匣圖示與選單
  GpuMonitor.cs      背景取樣、程序辨識、載入／釋放事件偵測
  Native.cs          NVML 與 DXGI 的呼叫
  Providers.cs       Ollama、ComfyUI、LM Studio 的查詢與載入／卸載
  Settings.cs        設定檔與開機自動啟動
  Util.cs            格式化、JSON、HTTP、連接埠查詢
  app.manifest       應用程式資訊清單
tools\MakeIcon.cs    編譯時產生圖示 app.ico
dist\VRAMPulse.exe   成品
```

### 測試用參數

| 參數 | 作用 |
|---|---|
| `--tray` | 啟動後直接縮在系統匣（開機自動啟動就是用這個） |
| `--dump 檔案 [秒數]` | 不開視窗，取樣幾秒後把所有讀數和期間的事件寫成文字檔 |
| `--screenshot 檔案 [settings]` | 開視窗 4 秒後把畫面存成 PNG 再結束 |
| `--screenshot 檔案 "cmd:指令;指令@秒數"` | 同上，但第 3 秒先模擬按下按鈕（例如 `cmd:comfy.free@5`） |

## 測試紀錄（2026-12-13，RTX 4060 Ti 8GB、驅動 610.88、Windows 11）

- 總用量、溫度、功耗跟 `nvidia-smi` 同時比對一致（2235 與 2236 MiB）。
- 用 PyTorch 實際占用 2 GB：隨即記到載入事件、程序標為 AI；按結束後 VRAM 從 4.35 GB 回到 2.23 GB，並記到釋放事件。
- 真的 ComfyUI 0.47.0：偵測到版本與狀態，「釋放模型」請求成功。
- Ollama、LM Studio：這台沒有安裝，用照官方 API 格式回應的模擬伺服器測過偵測、載入、卸載的請求內容。
- 常駐時記憶體約 135 MB，20 秒只用了 0.03 秒的處理器時間；自己占用的 VRAM 約 28 MB。

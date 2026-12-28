# 離線客體驗證

這組腳本驗證 Windows Shell、Windows Installer 和系統維護的實際結果。一般測試、建置與 GitHub Actions 不會啟動虛擬機。不要在實體主機上執行 `LabStart.ps1` 或 `LocalSweep.GuestProbe.exe`。

## 前置條件

使用已安裝的 VMware Workstation、PowerShell 7、專案 SDK 和可用的硬體虛擬化。取得授權後從 [Microsoft 評估中心](https://www.microsoft.com/en-us/evalcenter/download-windows-server-2025) 下載 Windows Server 2025 x64 英文 ISO，使用 Standard Evaluation Desktop Experience 的映像索引 2。本次測試媒體為 8,152,356,864 位元組，SHA-256 為 `7B052573BA7894C9924E3E87BA732CCD354D18CB75A883EFA9B900EA125BFD51`。這是本機下載後計算的識別值，沒有另行取得發行者公布的摘要。媒體變更時先查明來源、索引與條款。

虛擬機使用 4 GB 記憶體、4 個虛擬處理器與一個 48 GB 動態配置的全新虛擬磁碟。請預留約 30 GB 空間並監看用量，動態磁碟容量上限高於預估實際占用。客體中只接入安裝或測試光碟和獨立的序列輸出檔，停用網路、USB、共用資料夾、剪貼簿與拖放。請勿接入實體磁碟、既有虛擬機、VMware Tools 或私人資料。安裝回應檔含一次性客體本機密碼，所有 `artifacts` 內容均留在本機，不要分享客體磁碟、ISO、回應檔或完整日誌。

## 執行

先依主 README 以代號 `candidate1` 執行 `Build.ps1 -Package`。接受對應評估授權後才可使用以下參數。腳本只會建立新機，不接收現成 VMX。安裝過程會重新開機，請等待本次機名的 `setup.log` 出現 `READY` 並確認客體自行關機。

```powershell
pwsh -NoProfile -File .\lab\New-Lab.ps1 -Iso .\artifacts\server-lab-100\server2025.iso -IsoHash 7B052573BA7894C9924E3E87BA732CCD354D18CB75A883EFA9B900EA125BFD51 -AcceptServerEvaluation -Start
```

記下輸出的 `LS` 開頭機名。用該機名取代以下的 `<machine>`。第二步會核對封裝和兩份單檔程式中的產品組件，透過唯讀光碟送入同批 MSI 及測試程式。測試程式以真實應用清單核對產品碼。只對本次新裝的 LocalSweep 使用靜默選項，並檢查退出碼、登錄與安裝檔。這不涵蓋使用者手動操作的解除安裝畫面或其他軟體。

```powershell
pwsh -NoProfile -File .\lab\Invoke-Lab.ps1 -Machine <machine> -BuildId candidate1 -Start
```

### 客體內的驗收範圍

1. 在新機安裝同批 MSI，回讀產品碼、九檔及摘要，驗證離線視窗。傳統入口只擷取參數。真實解除安裝走批次入口的正式身分檢查與回讀，執行時僅對這份 MSI 附加安靜模式、禁止重啟及日誌參數。
2. 驗證不可讀和鎖定、單檔、第一筆完成後取消、同名衝突及 100 檔的實際回收與復原。另在客體的 Windows 暫存目錄建立一個逾期範例，在使用者暫存目錄建立獨立的 node_modules。比對原路徑、回執、內容與復原後 SHA-256。
3. 檢查即時狀態和磁碟健康。使用客體的固定 PowerShell 指令刷新 DNS，驗證回傳格式與筆數。只對客體唯一系統卷執行最佳化，核對退出碼、磁碟身分及健康狀態。這些檢查無法量化效能提升。未實際執行 SFC、ARP、額外 SSD 的 ReTrim 或 Windows Update 安裝。
4. 分析一個客體專用的個人檔案。將唯讀媒體上的同批 MSI 複製為 15 天前的下載樣本。兩者透過對應的實際辨識規則分別回收與復原，並比對內容。

### 驗證回執

這批驗收要求完整並依序排列的 26 行記錄。系統暫存測試另記錄 Shell 路徑是否只有上層目錄大小寫不同，兩種情況都必須確認檔案及父目錄身分。可先在主機執行 `pwsh -NoProfile -File .\tests\LabChecks.ps1`，僅用合成資料測試拒絕遺漏、換序、錯碼和不同機器的回執。真實測試只在上述客體內。

客體會在本機暫存目錄新建測試資料，透過正式掃描、試算和 Windows Shell 實作測試鎖定、權限拒絕、單檔回收復原、取消、同名拒絕覆寫和批次操作。測試檔會留在隔離磁碟。客體關機後執行 `pwsh -NoProfile -File .\lab\Test-Lab.ps1 -Machine <machine> -BuildId candidate1` 驗證該次回執，再讀取 `artifacts\<machine>\<run>.log`，每行必須有本次機名與執行編號，核對 MSI 摘要、單檔回收與復原的兩筆原始回呼碼、每個步驟及結尾 `COMPLETE`。失敗訊息以 UTF-8 的 Base64 保留，避免序列埠遺失中文字元。沒有完整回執就維持結果不明，請先確認虛擬機、原位置、回收筒與安裝狀態。標準流程在主機和客體各有獨占鎖，每台客體只接受一次實測，改用新的執行編號仍不可重送。不要移除鎖或重送同一批操作。評估客體的結果不代表 Windows 11 實機或其他原則設定。

# Mole Windows 與 LocalSweep 的功能對照

## 1.0.1 工作版複查

**尚未完全對齊。** 本次以 [Mole Windows 55f36fe 的命令清單](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L64-L99) 和 [LocalSweep 命令路由](src/CommandRouter.cs) 逐項查入口，再追到實際執行端。[相對舊基準的變動](https://github.com/tw93/Mole/compare/11b333259730142e9ae6ef906a1fad386c184d1e...55f36feed45af8dccee4dad237634c8d1a64187b) 不會自動進入 LocalSweep。下表是原始碼比對，沒有在主機執行清理、解除安裝、提權或修復。既有三段 Windows 11 回執不涵蓋本次 GUI 變更。

| 上游指令 | LocalSweep 目前能做的事與差距 |
| --- | --- |
| [clean](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L356-L397) | 一般掃描與回收不變。[進階快取](src/OwnerCache.cs)可單選 [npm 或 pnpm](src/OwnerCacheNode.cs) 及 [Windows 傳遞最佳化](src/DeliveryCache.cs)，每次另行確認不可復原。只支援能核實的標準位置與格式。Windows 不清除分享中、釘選或尚未完成的下載。 |
| [uninstall](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/uninstall.ps1#L814-L825) | [解除安裝](src/RemovalService.cs)支援特定 MSI、EXE 及 AppX 與受限殘留清理。[Steam 交接](src/RemovalSteam.cs)限一般權限、標準位置的 Valve 簽章客戶端及唯一遊戲編號。交付後等候登錄移除，不掃描遊戲殘留。 |
| [optimize](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/optimize.ps1#L797-L825) | [系統維護](src/MaintenanceService.cs)可勾選[一批工作](src/MaintenanceBatch.cs)，按清單順序執行，逐項核對條件與所需權限。第一個未完成結果會中止後續工作。SFC 和進階快取不得混入批次，真實 UAC 仍待隔離客體驗收。 |
| [analyze](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/analyze/update.go#L834-L1009) | [分析引擎](engine/NOTICE.txt)固定使用 V1.48.0-windows 的 JSON 介面。[空間分析](src/FilesPage.xaml.cs)另做清單、分布圖和重複群組。[檔案操作](src/AnalysisFileActions.cs)支援最多 20 份受支援檔案的多選開啟與分資料夾定位。預覽限單一文字檔前 64 KiB。執行檔、受保護、已排除及身分不符的檔案不交給外部程式。 |
| [status](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/metrics.go#L505-L515) | [監控](src/StatusSampler.cs)保留 CPU 前五名，從同一份完整樣本另外取工作集最大者，在記憶體用量超過 88% 時顯示[壓力診斷](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/diagnosis.go#L15-L32)。GUI 及 JSON 共用此判斷。 |
| [purge](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/purge.ps1#L600-L623) | [專案辨識](src/ProjectRules.cs)依專案標記、路徑與內容限制。Unity 受保護子樹從深層直接指定也略過，Library 整體另走既有專用審查。[專案視窗](src/ExtendedWindow.xaml.cs)可一次掃描全部已存位置，套用排除並去重。專案限回收。[上游刪除說明](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L122-L125) |
| [installer](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/installer.ps1#L34-L42) | [下載目錄 MSI 盤點](src/ExtendedRules.cs)同樣採 14 天、最多讀取 4,096 筆及檢查最大的 128 份候選。未驗證每一種 MSI 和重導目錄都會得到相同結果。 |
| [history](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L122-L125) | [本機紀錄](src/LocalArchive.cs)預設留在記憶體，可選擇保存。上游預設寫入操作日誌。 |
| [update](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L64-L78) | [更新檢查](src/UpgradeClient.cs)面向 LocalSweep 公開版本與自身的安裝驗證流程，未沿用 Mole 腳本更新機制。 |
| [remove](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L64-L99) | 由 LocalSweep 自身的 MSI／Windows 移除流程處理，不負責刪除 Mole 的安裝、設定或命令別名。 |

以上是 Windows 工作版的功能對照。外部工具、Steam、Windows Shell、提權及永久清除以隔離替身驗證，實際的端對端操作仍待指定客體測試。沒有逐條證明上游所有清理規則與本工具完全一致。

維護參考 [Microsoft 的 UAC 操作指引](https://learn.microsoft.com/en-us/windows/win32/uxguide/winenv-uac)，需要提升權限的按鈕顯示盾牌。重複檔參考 [dupeGuru 保留參照檔](https://github.com/arsenetar/dupeguru/blob/master/help/en/results.rst) 及 [Czkawka 偏好資料夾討論](https://github.com/qarmin/czkawka/discussions/680)，指定保留檔後才開放其餘副本核對，避免自動猜測要刪哪一份。

## 歷史基準與各項既有測試

基準為 [tw93/Mole 的 Windows 分支固定提交 11b3332](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/README.md) 和本機 LocalSweep 1.0.0 候選版。這裡比對的是公開 Windows 命令、操作結果及保護範圍，不含 macOS、商業版或後續提交。實際隨附的分析引擎版本為 [V1.48.0-windows](engine/NOTICE.txt)。

**七個主要工具都有 GUI 對應入口，仍有行為差異。** 下表把「能做什麼」與「驗到了什麼」分開。原版依固定提交的原始碼核對，沒有在使用者電腦上執行 Mole 的寫入指令。沒有宣稱每個第三方程式、每種媒體或每條快取路徑都已實機比對。

| 階段與上游項目 | LocalSweep 的入口與結果 | 差異與驗收依據 |
| --- | --- | --- |
| 13 · [clean](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/clean.ps1) 使用者暫存、記錄、錯誤報告 | 進階清理查已知位置，選取、顯示原因、演練後回收 | 一般需超過 7 天。WER 同份報告中有活動或讀取不全就保留。驗舊檔、新檔及同目錄兩筆回執時間。 |
| 13 · 瀏覽器 | Chrome、Edge 與部分測試通道、Firefox、Brave、Vivaldi、360、夸克等 | 只查明確快取位置。驗設定檔鎖和帳密、Cookie、擴充套件狀態隔離。 |
| 13 · 應用與開發工具 | Office、Discord、VS Code、JetBrains、Cursor、Trae、Qoder、Docker 記錄等 | 共享套件、更新中資料及無法認定用途的快取保留。沒有直接清空 Docker 資料或執行套件管理器。詳見[規則表](src/ExtendedRulesCatalog.cs)。 |
| 13 · 遊戲平台與 `--game-media` | Steam、Epic、EA、Ubisoft、Battle.net 等快取。錄影、重播、截圖另選 | 媒體需超過 90 天。驗未選用與 89 天樣本均不納入。 |
| 13 · `--gpu-shaders` | 進階清理另選顯示卡快取 | 含 DirectX、Vulkan 等已知位置。顯示卡更新工作和驅動封存保留。瀏覽器自己的 GPU 快取屬瀏覽器。 |
| 13 · `--system` | 額外列出 Windows Temp、輪替 CBS、系統 WER、GOG 等 | 管理員加上額外同意才可執行。Windows Update 下載保留。普通預覽的系統項目仍僅分析。Windows Temp 是本機額外允許的有限規則。 |
| 13 · [保護路徑](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/core/base.ps1#L218) 與 `--whitelist` | 排除整棵子樹，若有後代被排除，整個目錄不能回收 | 測 Microsoft 憑證、金鑰及 Start Menu 完整區段與相似名稱。有保存選項，預設記憶體。 |
| 14 · [purge](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/purge.ps1) 與 `--paths` | 進階清理選專案建置產物，設定內管理常用位置。內建 12 個可能根目錄 | GUI 一次選一個根，命令列可彙整。最多向下四層。拒絕磁碟根、連結、追蹤檔、鎖定與無法確認的狀態。 |
| 14 · 專案產物 | 16 種目錄另加專案直屬 `*.log`，清單如下 | 需有專案標記、內容證據與使用狀態檢查。驗混入原始碼、目錄變更與排除後代。[辨識](src/ProjectRules.cs) ／ [保護](src/ProjectRulesGuards.cs) |
| 15 · [uninstall](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/uninstall.ps1) 清單、查詢、排序、重掃、批次 | 應用程式 → 完整解除安裝。支援 `--list`、`--rescan`、`--dry-run` 顯示核准方式 | 先核准每個身分。程式不執行任意登錄指令。取消只停止等待與後續項目，失聯後同工作階段禁止重送。 |
| 15 · MSI | [兩種入口](src/AppsWindows.cs)核對本機唯一登錄、名稱、發行者、版本與保護清單 | 一般入口交給 Windows。完整入口等待並回讀。舊 Server 客體只驗 LocalSweep。Windows 11 測試另含指定的 7-Zip 及殘留，須依當批回執判定。 |
| 15 · EXE、Steam、商店 | [EXE](src/RemovalExecutable.cs) 限可確認路徑、原廠簽章、發行者及參數。[AppX](src/RemovalPackages.cs) 限目前帳戶可卸載的 Store 主套件 | 未重現 Steam URI、任意靜默參數及跨帳號移除。無法確認時請使用 Windows 設定。以合成資料和唯讀盤點驗證，未卸載第三方產品。 |
| 15 · 剩餘安裝目錄 | 重新讀取登錄與安裝位置，檢查原目錄身分、共用關係及內容，另選同磁碟殘留回收 | 只交接可證明獨占的指定暫存或記錄。未知內容、遊戲存檔和共用目錄均保留。[測試](tests/RemovalChecks.cs) |
| 16 · [optimize](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/optimize.ps1) 診斷 | 系統維護提供磁碟健康、啟動項計數、離線更新盤點及 DISM CheckHealth | 一次確認一項。更新清單可能過時。這裡沒有自動安裝更新或 DISM 修復。 |
| 16 · 網路及系統檔 | 重新整理 DNS、清除 ARP、SFC 掃描與修復 | [固定指令](src/MaintenanceCommand.cs)，未確認、權限不足或結果不明會阻擋後續變更。SFC 和 ARP 僅驗命令與保護條件。 |
| 16 · 磁碟最佳化 | 系統磁碟由 Windows 決定方式，其他分割區只對核實的健康 NTFS 或 ReFS SSD 提供 ReTrim | 核對電源、磁碟與卷身分。成功回讀同卷健康狀態只能證明指令完成，無法證明加速。 |
| 17 · [status](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/status.ps1) 與[程序警示](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/cmd/status/main.go) | 即時監控可暫停、繼續，含程序、各核心、記憶體、容量、讀寫、網路、供電及開機時間 | 健康分數有計算說明，缺數據不評分。測 PID 重用、暫停和資料缺失。 |
| 17 · 串流 | `status --json` 或 `status --watch --interval=2s`，可用 `--proc-cpu-threshold`、`--proc-cpu-window`、`--proc-cpu-alerts=false` | 支援 ms、s、m、h 單一單位。每行一筆 JSON。約需半秒取樣，短間隔以實際取樣速度為準。測管線接收兩筆再關閉。 |
| 18 · [installer](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/installer.ps1) | 預設 Downloads 直屬、建立及修改至少 14 天的 MSI，驗資料庫與檔案身分 | 和上游一樣先看前 4,096 項，最多取 128 個候選。另保留 30 天的深層掃描支援 EXE、AppX 等。 |
| 18 · [analyze](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/analyze.ps1) | 磁碟概覽、空間分析、資料夾下鑽、大檔、重複檔、分布圖、JSON。手選項目可另行回收復原 | 不對應終端快捷鍵。手選限可驗證的個人資料範圍，空間分析一次交接一個項目。任意磁碟上的檔案不能直接移動。 |
| 18 · [history](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/history.ps1) | 工作階段內可復原。可選擇保存操作報告，`history --limit 20` 可指定 1 至 200 筆，GUI 可匯出 | 既有歷史只能查閱，不能從 JSON 重建回收憑據。舊版 Mole 設定及歷史不自動匯入。 |
| 18 · [update](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/update.ps1) | 查公開正式版，使用者確認後下載，核對 SHA-256、產品和版本，再經同意交給 Windows Installer | 不更新 Mole 本身。尚無真實較新版升級證據。建立新版需檢查相依、更新 ProductCode、維持 UpgradeCode、同步發行規則及升級測試。 |
| 18 · [remove](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/bin/remove.ps1) | 移除本機相符的 LocalSweep 安裝版，需手動確認 | 不刪除可攜版、其他軟體、個人紀錄或 Mole。自我移除按鈕未作真人互動測試。 |
| 18 · [命令入口](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/mole.ps1) | 無參數進 GUI。提供 `--help`、`--version`、`--debug`、`--out` 和 `--gui` | 命令列為唯讀報告，JSON 欄位、除錯資訊和退出方式依本機程式設計。未複製 shell 別名、原版逐行日誌與無人值守寫入。 |

### 清理規則逐項核對

下列 38 組按原版五份清理腳本中的清理函式列出。點選項目可開啟固定提交的對應函式。比對本機的[一般規則](src/RuleCatalog.cs)、[額外規則](src/ExtendedRulesCatalog.cs)、[執行前檢查](src/ExtendedRules.cs)與[樣本斷言](tests/ExtendedRulesChecks.cs)。此表屬於程式碼對照，沒有把檔名相似或規則存在算成實機成功。

「有限」表示允許回收其中可核實的項目。「另選」表示還須開啟範圍或提高權限。「保留」包含只顯示分析以及直接跳過的受保護位置。「系統管理」表示在本機盤點後可另開 Windows 處理。原版的 `clean` 和 `purge` 有永久刪除行為，本機一律要求 Windows 提供回收方式，沒有永久刪除後備操作。

| 原版入口 | 本機處理 | 可處理的範圍或保留原因 |
| --- | --- | --- |
| [使用者 Temp](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/user.ps1#L22) | 有限 | 指定暫存副檔名與天數。沒有逐一處理所有檔案類型。 |
| [WER 及 CrashDumps](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/user.ps1#L68) | 有限 | 檢查同份報告是否仍有活動。部分檔案、類型或目錄保持原狀。 |
| [Squirrel 更新暫存](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/user.ps1#L121) | 保留 | 提示改由原程式管理。 |
| [Electron 更新暫存](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/user.ps1#L160) | 另選 | 只允許確認已安裝的同名同版且無其他待更新內容的舊 installer.exe。 |
| [使用者記錄](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/user.ps1#L179) | 有限 | 限已知 Temp、Roaming 及指定產品的記錄位置。 |
| [瀏覽器](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/caches.ps1#L22) | 有限 | Chrome 正式、Beta、Canary，Edge 正式、Beta、Dev，Brave、Vivaldi、360、夸克、BrowserOS、Firefox、Opera。限制已知設定檔位置。 |
| [飛書、Lark](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/caches.ps1#L89) | 有限 | 依使用者設定檔和分區辨識指定快取，不清除帳號目錄。 |
| [應用程式快取](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/caches.ps1#L122) | 有限 | Discord 各通道、Vesktop、Slack、Teams、Cursor、Windsurf、Obsidian、Notion、Kiro、CodeBuddy、Qoder、Trae、T3 Code、QQ、剪映、CapCut 等。按程序與鎖定狀態攔截。 |
| [顯示卡](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/caches.ps1#L246) | 另選 | NVIDIA、AMD、Intel、DirectX、Vulkan。回收前提示重新編譯。 |
| [Office](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L22) | 有限 | Wef、Templates、Word、Excel、PowerPoint 暫存。保留 Outlook 離線通訊錄。 |
| [OneDrive](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L59) | 有限 | 只處理安裝記錄。 |
| [Google Drive](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L76) | 有限 | 只處理 DriveFS 記錄與直屬暫存。 |
| [Adobe](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L105) | 有限 | 媒體、波峰和 Camera Raw 等指定快取。保留 Team Projects。 |
| [Autodesk](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L135) | 有限 | 在指定版本目錄下找 Cache。 |
| [遊戲平台](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L160) | 有限 | Steam、Epic、EA、Origin、Ubisoft、Battle.net 和另選的 GOG。排除遊戲庫與存檔。 |
| [遊戲媒體](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/apps.ps1#L317) | 另選 | 顯示卡錄影、Game Bar、OBS、Medal、Overwolf、Outplayed、Steam 螢幕擷取與指定遊戲記錄。 |
| [Node 套件管理](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L183) | 保留 | 識別部分 npm、pnpm、Yarn、Bun 儲存區。不從 PATH 啟動工具清空共享內容。 |
| [Node 建置](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L230) | 有限 | node-gyp、Electron、TypeScript。 |
| [uv](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L287) | 保留 | 只辨識預設位置，不執行 uv 清理命令。 |
| [Python](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L364) | 有限 | pip 的部分快取、pyenv、Poetry 與 Conda 暫存。另在專案規則檢查 pytest。 |
| [.NET](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L415) | 有限 | NuGet v3 指定資料檔與 MSBuild 暫存。保留共用套件及外掛。 |
| [Go](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L450) | 保留 | 預設的模組下載和建置快取。不讀取自訂工具的清理指令。 |
| [mise](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L490) | 保留 | 只辨識已知位置。 |
| [Rust](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L579) | 有限 | 處理 Rustup 預設下載位置。保留 Cargo 共用套件，不從環境變數擴大範圍。 |
| [Docker](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L670) | 保留 | 上游也不自動 prune 建置快取。本機可另外預覽 Docker 日誌及盤點 Docker、WSL 虛擬磁碟。 |
| [雲端工具](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L681) | 有限 | gcloud 記錄。Terraform 共用外掛只辨識。 |
| [Elixir](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L704) | 有限 | Hex 快取。保留安裝的工具。 |
| [Haskell](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L729) | 有限 | Stack 快照下的暫存檔。 |
| [OCaml](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L755) | 有限 | Opam 下載和指定 repo 快取。 |
| [編輯器](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L781) | 有限 | Code、Insiders、C++ 工具、Zed、Sublime Text、Atom 的指定位置。 |
| [IDE](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L846) | 有限 | Visual Studio 元件和圖像快取、JetBrains 的 caches 與 index。 |
| [GitHub CLI](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L883) | 保留 | 不碰設定及權杖，也不自動回收相關快取。 |
| [AI 命令列舊版](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/dev.ps1#L1230) | 保留 | 保留執行檔與對話資料。未重現逐版本淘汰與啟動器清理。 |
| [Windows 記錄](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/system.ps1#L23) | 另選 | 系統 WER、指定暫存和已輪替的 CBS 記錄。保留使用中的 CBS.log。 |
| [MSI 記錄](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/system.ps1#L52) | 有限 | 已知暫存位置中至少 30 天的 MSI 記錄。與下載目錄的 MSI 套件分開。 |
| [NVIDIA 安裝封存](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/system.ps1#L124) | 保留 | 識別預設驅動封存根，不判定整個目錄可回收。 |
| [NVIDIA 更新檔](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/system.ps1#L216) | 另選 | 第 20 階段可手選並核對兩份佇列、閒置及內容。釘選或無法確認的工作保留。 |
| [傳遞最佳化](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/lib/clean/system.ps1#L356) | 系統管理 | 在系統維護盤點本機服務的已完成且未釘選快取。另經確認可開啟 Windows 儲存空間。不直接呼叫服務刪除快取。 |

### 專案產物

| 類別 | 目錄或檔案 |
| --- | --- |
| JavaScript | `node_modules`、`.next`、`.nuxt`、`.turbo`、`.parcel-cache` |
| Python | `.venv`、`venv`、`__pycache__`、`.pytest_cache` |
| Go、PHP、Rust、JVM | `vendor`、`target`、`.gradle` |
| 建置、發行與 .NET | `build`、`dist`、`bin`、`obj` |
| 記錄 | `*.log` |

### 如何驗證

依 [README 的封裝命令](README.md#封裝與發行) 產生全新代號的成品。核心與視窗測試使用測試樣本及替身。[命令列測試](tests/CommandChecks.ps1) 呼叫實際發佈檔。[隔離測試](lab/README.md) 先核對已登記的客體，沿用現有虛擬機及映像。測試使用同批 MSI、ZIP 與清單，並核對主程式與測試程式共用的組件。正式驗收需要同批套件的單次完整序列回執。真實測試與一般單元測試的證據分開保留。

Windows 操作契約可參照 [IFileOperation 旗標](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags)、[傳遞最佳化狀態](https://learn.microsoft.com/en-us/powershell/module/deliveryoptimization/get-deliveryoptimizationstatus?view=windowsserver2025-ps)、[Windows 儲存空間入口](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)、[Clear-DnsClientCache](https://learn.microsoft.com/en-us/powershell/module/dnsclient/clear-dnsclientcache?view=windowsserver2025-ps)、[Optimize-Volume](https://learn.microsoft.com/en-us/powershell/module/storage/optimize-volume?view=windowsserver2025-ps)、[Upgrade 表](https://learn.microsoft.com/en-us/windows/win32/msi/upgrade-table)與 [RemoveExistingProducts](https://learn.microsoft.com/en-us/windows/win32/msi/removeexistingproducts-action)。

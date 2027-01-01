# Mole Windows 與 LocalSweep 的功能對照

1.0.2 候選版沿用下列功能與差距。此次更新版本、套件識別和[首次使用指南](README.md#第一次使用)，未重新比對上游。正式發布仍需[同批簽章與完整驗收](#release-gaps)。

## 1.0.1 工作版複查

**十個命令都有 GUI 入口，七項仍有功能缺口，安裝包核心規則相近，更新與移除採不同發行機制。** 固定比對 [LocalSweep 021b7af](https://github.com/reaganfue/LocalSweep/commit/021b7af5aaf7d99c353362b8bda1f7f899ae17fb) 與 [Mole Windows 55f36fe](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L64-L99)。查閱[命令](src/CommandRouter.cs)、[視窗入口](src/ToolsFlow.cs)及執行端。此處記錄原始碼能力，沒有逐一實測每種 Windows 環境。已有入口不能證明功能完全相同。

[CLI 與 GUI 差異](#cli-gui) · [待辦與驗收例](#next-work) · [正式驗收缺口](#release-gaps) · [38 組清理規則](#clean-rules) · [操作說明](README.md)

| 上游指令 | LocalSweep 目前能做的事 | 差距或設計差異 |
| --- | --- | --- |
| [clean](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L356-L397) | 一般清理仍使用回收流程，新增開發快取、AI 舊版盤點與模式排除。[進階快取](src/OwnerCache.cs)可單選 [npm 或 pnpm](src/OwnerCacheNode.cs) 及 [Windows 傳遞最佳化](src/DeliveryCache.cs)，每次另行確認不可復原。只支援能核實的標準位置與格式。Windows 不清除分享中、釘選或尚未完成的下載。 | 部分 · C1–C3 見下方限制，U1 待實機驗收 |
| [uninstall](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/uninstall.ps1#L814-L825) | [解除安裝](src/RemovalService.cs)支援特定 MSI、EXE 及 AppX 與受限殘留清理。[Steam 交接](src/RemovalSteam.cs)限一般權限、標準位置的 Valve 簽章客戶端及唯一遊戲編號。交付後等候登錄移除，不掃描遊戲殘留。 | R1 已補安全提示與等候，R2 已補容量來源與受限量測 |
| [optimize](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/optimize.ps1#L797-L825) | [系統維護](src/MaintenanceService.cs)可勾選[一批工作](src/MaintenanceBatch.cs)，按清單順序執行，逐項核對條件與所需權限。第一個未完成結果會中止後續工作。SFC 和進階快取不得混入批次，真實 UAC 仍待隔離客體驗收。 | M1 已補一鍵診斷，見下方驗收 |
| [analyze](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/analyze/update.go#L834-L1009) | [分析引擎](engine/NOTICE.txt)固定使用 V1.48.0-windows 的 JSON 介面。[空間分析](src/FilesPage.xaml.cs)另做清單、分布圖和重複群組。[檔案操作](src/AnalysisFileActions.cs)支援最多 20 個合格項目的多選開啟與分資料夾定位，含個人資料夾。預覽限單一文字檔前 64 KiB。執行檔、受保護、已排除及身分不符的檔案不交給外部程式。 | 部分 · A1，A2、A3 見下方驗收 |
| [status](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/metrics.go#L505-L515) | [監控](src/StatusSampler.cs)保留 CPU 前五名，從同一份完整樣本另外取工作集最大者，在記憶體用量超過 88% 時顯示[壓力診斷](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/diagnosis.go#L15-L32)。GUI 及 JSON 共用此判斷。 | 部分 · S1、S2 |
| [purge](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/purge.ps1#L600-L623) | [專案辨識](src/ProjectRules.cs)依專案標記、路徑與內容限制。Unity 受保護子樹從深層直接指定也略過，Library 整體另走既有專用審查。[專案視窗](src/ExtendedWindow.xaml.cs)可一次掃描全部已存位置，套用排除並去重。專案限回收。[上游刪除說明](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L122-L125) | PGR1 已補分組、排序及未涵蓋提示 |
| [installer](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/installer.ps1#L34-L42) | [下載目錄 MSI 盤點](src/ExtendedRules.cs)同樣採 14 天、最多讀取 4,096 筆及檢查最大的 128 份候選。未驗證每一種 MSI 和重導目錄都會得到相同結果。 | 核心相近，另驗路徑、大小及資料庫欄位 |
| [history](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L122-L125) | [本機紀錄](src/LocalArchive.cs)預設留在記憶體，可選擇保存。上游預設寫入操作日誌。 | 部分 · H1 |
| [update](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L64-L78) | [更新檢查](src/UpgradeClient.cs)面向 LocalSweep 公開版本與自身的安裝驗證流程，未沿用 Mole 腳本更新機制。 | 發行方式不同，CLI 僅查詢 |
| [remove](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L64-L99) | 由 LocalSweep 自身的 MSI／Windows 移除流程處理，不負責刪除 Mole 的安裝、設定或命令別名。 | 發行方式不同，保留偏好與個人紀錄 |

<a id="cli-gui"></a>

## 只有 LocalSweep CLI 能直接指定或輸出的項目

以套件內的 `LocalSweep.exe` 為準。[命令解析及回傳值](src/CommandRouter.cs) 與 [GUI 導向](src/ToolsFlow.cs) 是不同入口。CLI 報告預設唯讀，不能直接清理、解除安裝、維護或自我移除。使用 `--gui` 仍須操作視窗。根目錄 [LocalSweep.cmd](LocalSweep.cmd) 不轉送命令列參數。

| 操作 | CLI | GUI 與限制 |
| --- | --- | --- |
| 更新頻率 | `status --watch --interval 2s` | [即時監控](src/StatusWindow.xaml.cs) 預設每秒更新，可暫停及調整間隔。 |
| CPU 警示 | 搭配 `--watch` 指定 `--proc-cpu-threshold`、`--proc-cpu-window`、`--proc-cpu-alerts=false` | 預設單一程序超過 100% 持續 5 分鐘。可調整門檻、持續時間或關閉，套用與繼續取樣會重新計時。上游 [Go 工具](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/main.go#L26-L33) 有這些旗標，[Windows 包裝腳本](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/status.ps1#L62-L67) 只轉送 JSON、串流與間隔。 |
| 記憶體與監控輸出 | `status` 快照含可用的 `TopMemoryProcess`，`--watch` 逐行輸出 NDJSON | 從同次完整樣本顯示工作集最大者，超過 88% 額外提示。支援 JSON 快照及逐行 NDJSON 錄製，暫停時不寫入。 |
| 掃描所有預設專案位置 | 不帶路徑的 `purge` 使用全部已存位置，未儲存時使用所有符合條件的預設位置 | [專案視窗](src/ExtendedWindow.xaml.cs) 預設單一位置。有多個已存位置時可勾「掃描全部常用位置」。未儲存且有多處可用時改為「掃描全部預設位置」。 |
| 最近 N 筆紀錄 | `history --limit N`，1 至 200，預設 20 | [偏好與歷史紀錄](src/ArchiveWindow.xaml.cs) 預設最近 20 筆，可改 1 至 200 或全部。匯出顯示範圍，包含本次記憶體紀錄。另開 CLI 只能讀已保存事件。 |
| 完整報告另存 | `uninstall --list`、`analyze`、`optimize`、`status`、`update`、`remove` 可用 `--out 新檔名` | 六項皆可[在原視窗另存](README.md#監控設定與另存報告)。分析分磁碟總覽及完整掃描結果。維護報告列目前權限限制。更新可在下載前另存，查詢失敗不沿用舊結果。移除僅匯出產品碼、版本與操作提示。 |
| 統一輸出與診斷 | 一般報告包含 `command`、`readOnly`、`result`、`diagnostics`。加 `--debug` 才附環境及耗時等資料，`--watch` 不可合用 `--out` | 進階清理（含專案、安裝包）可匯出每列大小、勾選和限制，歷史可匯出事件陣列。兩者都沒有 CLI 外層格式。 |

**已經有 GUI 的項目**　「進階清理」提供系統、遊戲媒體與顯示卡選項。排除清單和常用專案位置對應 `clean --whitelist`、`purge --paths`。「完整解除安裝 → 重新掃描」會重新讀取清單。CLI 的 `--list`、`--rescan` 也都讀取清單，沒有另一套清除動作。通用 `--dry-run`、`--json` 不會額外產生 GUI 的策略演練結果。

<a id="next-work"></a>

## 待辦與驗收例

優先級供接手時選題，後續開發仍需依當次授權保留保護措施。以下列出工作樹進度、兩端差距與需要保留的限制。最後一欄是驗收例，尚未以此表做正式實機測試。更新時沿用 ID，列出對應提交、已驗案例與剩餘限制。

| ID | 現況與差距 | 可用來判斷是否補齊的例子 |
| --- | --- | --- |
| P0 · A1 空間總覽 | **部分完成**。工作樹在指定範圍內以[現有索引彙整](src/SpaceOverview.cs)舊下載、AppData、虛擬磁碟、模型及其餘占用。可查看受限明細與整體分布。尚缺跨範圍與其他專屬來源。[Mole 總覽](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/analyze/overview.go#L20-L109) 列 Home、AppData、Program Files、ProgramData、舊下載、Temp、Windows.old、NVIDIA、npm、pip、uv、Gradle、JetBrains、Hugging Face、Docker、Podman、WSL。本機無路徑報告只列磁碟，[解析器](src/Scanner.cs) 未保留 [insight、cleanable、last_access](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/analyze/json.go#L234-L252)。 | 含超過 90 天的下載、AppData 與虛擬磁碟時，能從一頁找出占用來源、大小、限制與下一步。避免重複計量，盤點項目不可送清理。 |
| P0 · A2 分析結果 | **工作樹已實作，隔離驗證**。[掃描中的本層清單](src/DirectoryPreview.cs) 先篩選、排序，顯示前 100 項。完成後[分布圖清單](src/FilesPage.Directory.cs)可查看本層全部。保留掃描摘要與側欄索引分開的設計。對照[掃描中逐列更新、切換即時排序及一般目錄篩選](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/analyze/update.go#L812-L834)。 | 大量檔案讀取時切頁再返回，仍可辨認進度、部分結果和失敗。取消或改查詢後，不讓過期結果覆蓋新畫面。 |
| P0 · A3 一般多選 | **工作樹已實作，隔離驗證**。[一般多選核對](src/AnalysisBatch.cs)最多 128 項，分布圖可跨層勾選、開啟或定位多個資料夾。對照[上游多選](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/analyze/update.go#L945-L1009)，一般回收與保留副本核對分開。 | 用兩份合法個人檔案、已排除項及父子目錄混選，核對總量、拒收原因與重複計數。取消不移動，回收前重驗，保留副本不可移動。 |
| P0 · G1 GUI 操作 | **工作樹已實作，隔離驗證**。已補齊[監控設定、工作集最大程序、全部預設位置、歷史筆數和六項報告](#cli-gui)。管線、腳本參數與除錯資訊另列用途。 | 用相同資料和設定核對畫面與報告。沒有已存位置且有兩個預設目錄時，兩邊均能一次查到兩處。另存遇同名檔不覆寫。 |
| P0 · U1 權限 | **工作樹已實作，隔離驗證**。[系統維護](src/MaintenanceWindow.xaml.cs)與[進階清理](src/SystemCleanupElevation.cs)分別處理單項 UAC。進階清理僅受理可核實原始身分的固定系統項目。 | 在一般權限視窗選一項，明示用途與範圍。拒絕時保留原清單，核准只適用該項，下一項重新核對。 |
| P1 · C1 開發快取 | **工作樹已實作可回收與盤點部分，隔離驗證**。[開發快取](src/PackageCaches.cs)與[案例](tests/PackageCacheChecks.cs)已補 Go 舊建置資料檔、共用快取容量及 pip 保護。未新增 [Bun](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L245-L287)、[uv、pip](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L359-L451)、[Go、mise](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L531-L575) 原生操作。Yarn、Go 模組、Cargo、NuGet 外掛、Terraform、GitHub CLI 舊 JSON 等只盤點。 | 分開核對可回收檔、僅盤點項與原工具的永久操作。以非標準安裝、工具使用中、混入個人檔與排除後代驗證拒收。擴大永久操作先取得同意。 |
| P1 · C2 AI 舊版 | **工作樹已實作辨識，僅查看**。對照 [Claude、Codex、Cursor Agent、Copilot CLI 舊版辨識](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L1275-L1324)。點選[進階清理](src/AiReleases.cs)的 AI 選項後才辨識，不回收版本。編輯器編譯快取和模型盤點另計。 | 合成新舊並存、正在使用、更新中及身分不明的案例。保護現用程式、帳號、對話、模型和金鑰。 |
| P1 · C3 其他清理 | **工作樹已實作，隔離驗證**。見[規則明細](#clean-rules)。Squirrel、Outlook 離線通訊錄、NVIDIA 解壓封存保留。重導 TEMP、非標準 Chromium 快取、Electron 待更新另列原因。[排除清單](src/Exclusions.cs)支援本機完整路徑中的分段 `*`、`?`，方括號照原字比對，與[上游萬用字元](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/core/base.ps1#L701-L709)有差異。 | 以重導 TEMP、非標準設定檔、待更新檔和字面含括號的路徑比對。逐項記錄可選、保留或禁讀原因，避免擴大既有權限。 |
| P1 · M1 維護 | [上游預演](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/optimize.ps1#L797-L825) 仍查磁碟、啟動項、離線更新。**工作樹已實作，隔離驗證**。GUI「一鍵診斷」和 `optimize --diagnose` 共用[三項唯讀診斷](src/MaintenanceDiagnosis.cs)。逐碟列出編號、名稱、狀態與建議，可匯出彙總。預設 CLI 仍只列計畫。[同型號磁碟](tests/DiskReceiptChecks.cs)及[視窗案例](tests/DiagnosisChecks.cs)另核對缺號、部分失敗與取消。 | 用一顆正常、一顆告警的假磁碟，確認能指出是哪一顆、異常原因及下一步。分開診斷和修復。兩邊 DISM 都只檢查映像健康。 |
| P1 · R1 解除安裝 | [上游](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/uninstall.ps1#L720-L765) 有安靜命令、Inno／NSIS 參數及特例處理。**工作樹已實作，隔離驗證**。[本機 EXE](src/RemovalExecutable.cs) 保留互動式核准範圍，安靜命令僅用於辨識及防護。[隱藏別名](tests/RemovalChecks.cs)與[共用位置](tests/RemovalAdvisoryChecks.cs)會影響唯一性、移除回讀或殘留交接。[完整解除安裝](src/AdvancedAppsWindow.xaml.cs) 提供 [MSI 忙碌等候](src/InstallerGate.cs)、[24 小時記憶體快取](src/RemovalListCache.cs)、[殘留位置預覽與部分 OEM 充電上限提醒](src/RemovalAdvisory.cs)。[視窗案例](tests/RemovalWindowChecks.cs) 覆蓋重新掃描、取消、安裝資訊變更與 1618。一般單筆 MSI 忙碌即提示。真實安裝服務及簽章交接待實機驗收。 | 缺可信簽章或只有未核准參數時，顯示限制和 Windows 替代入口。移除結果不明就停止批次，不能直接執行任意登錄命令。 |
| P1 · R2 容量 | **已實作，隔離驗證**。完整解除安裝與 CLI 共用[容量來源與限制](src/InstallationSizes.cs)。AppX、缺值及超過 10 GiB 的估值只在核實獨立安裝位置後嘗試[量測](src/InstallFootprint.cs)。一般清單另取登錄估值。實際套件與權限組合待實機驗收。 | [目錄樣本](tests/InstallFootprintChecks.cs)與[清單、快取、視窗](tests/InstallationSizeChecks.cs)比對缺值、大型程式、共用目錄與拒讀情境。區分估值、量測和未知，不用零代替未知。 |
| P1 · PGR1 專案分組 | **已實作，隔離驗證**。保留 16 類目錄及直屬日誌辨識。[彙整](src/ProjectInventory.cs)依完整專案路徑去重計算可選容量，[視窗](src/ExtendedWindow.Projects.cs)提供[依專案彙總容量、排序和整組選取](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/purge.ps1#L791-L821)及未涵蓋位置提示。部分 Git worktree、缺套件證據的產物會保留。 | [容量案例](tests/ProjectCapacityChecks.cs)及[分組演練](tests/ProjectGroupChecks.cs)使用重疊根、同名專案、無法讀取位置和受保護產物。核對容量、隱藏勾選及略過原因，保留追蹤檔與個人檔。真實回收待客體驗收。 |
| P2 · S1 監控 | **S1.1 已實作，隔離驗證**。[監控視窗](src/StatusWindow.xaml.cs)在兩個週期未更新時提示資料可能已過期。仍缺[硬體型號、刷新率、分頁檔、系統快取、卸除式磁碟與外接區分、IP、代理、電池健康及循環](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/metrics_windows.go)，以及網路歷程、核心顯示偏好與完整診斷。 | [WPF 案例](tests/StatusSettingsChecks.cs)涵蓋等待、長間隔、暫停、中斷與恢復。未實測外接儲存裝置，外接 SSD 仍可能被列為固定磁碟。上游 Windows 也沒有完整 SMART 讀值。 |
| P2 · S2 計算 | **S2.1 已標明總工作集，隔離驗證**。保留[本機](src/StatusSampler.cs)超過門檻才警示的判斷。[上游警示](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/process_watch.go#L88-L95)含等於門檻。上游採私人工作集，本機採總工作集，程序排名可能不同。 | [WPF 案例](tests/StatusSettingsChecks.cs)核對兩處標示及 CPU 前五名以外的記憶體首位。若日後調整計算，再核對剛好 100% 持續 5 分鐘及兩種工作集排名相反的樣本。 |
| P2 · H1 紀錄及報告 | **H1.1～H1.3 已實作，隔離驗證**。[歷史視窗](src/ArchiveWindow.xaml.cs)分列操作次數與項目數，回收及復原顯示結果摘要，可只看失敗、結果不明及未執行項目。仍缺[工作階段分組、跨事件的分類統計與日誌輪替](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/core/history.ps1#L23-L90)。 | [WPF 案例](tests/GuiReportChecks.cs)核對 2 次操作共 13 項、500 項中 3 項失敗、舊狀態與無法讀取的紀錄。篩選不縮減匯出範圍。預設不保存，既有紀錄僅供查閱。 |

**A1 第一輪**　基於 `021b7af` 的未提交工作樹。[核心樣本](tests/SpaceOverviewChecks.cs)涵蓋 14 GiB 分拆、時間邊界、重導至另一資料夾或磁碟根目錄、模型、虛擬磁碟、五萬筆合成索引與途中取消。[隔離視窗](tests/FilesWindowChecks.cs)核對混合來源、占用與限制、排除變更、切頁、取消、零與未知。尚未做正式客體驗收。後續保留其他已知位置及引擎欄位的差距。

**A2 分析結果**　同一工作樹的[核心案例](tests/InventoryChecks.cs)核對 50,001 項的排序、同容量順序、上限與篩選。[WPF 案例](tests/FilesWindowChecks.cs)用隔離檔案暫停列舉，確認容量從 11 B 更新至 42 B、失敗與略過分列、切頁續讀、舊查詢丟棄、取消、下鑽及重設。另以五萬筆合成清單驗證離頁後更新。暫時結果不提供檔案操作。完成後保留整體分布及原有大型檔案搜尋。未執行正式客體驗收。

**A3 一般多選**　[隔離案例](tests/AnalysisBatchChecks.cs)涵蓋兩個目錄的開啟與定位替身、跨層勾選與取消、順逆序父子去重、排除、已知副本及新增空目錄。確認視窗顯示納入、略過與隱藏項目，仍需額外同意。實際 Windows 外部開啟、回收和復原待實機驗收。

**C2 AI 舊版**　[合成安裝目錄](tests/AiReleaseChecks.cs)與[操作畫面](tests/AiReleaseWindowChecks.cs)核對新舊版本、鎖定和僅查看狀態。保留最新及可核對的使用中版本。依 [Cursor Windows 安裝程式](https://cursor.com/install?win32=true)核對版本目錄的 `cursor-agent.exe` 或 `node.exe` 與 `index.js` 組合。核對常駐的 `promote-staged.cmd`，不執行腳本。若只剩相依檔、入口不明、有待替換的啟動器或執行中標記，整組保留。一般[敏感資料保護](src/ProtectedPaths.cs)仍涵蓋 `.codex`。只有明確勾選 AI 時才核對固定獨立安裝子目錄的版本與鎖定資訊。版本標記最多 256 位元組，啟動連結只比對指向文字，未放寬一般掃描和回收規則。OneDrive 安裝日誌仍受[同步保護](src/SyncProtection.cs)阻擋。空間分析另用禁讀規則，若要完全避免讀取，請先將完整路徑加入本次禁讀目錄。

**C3 其他清理**　[保留案例](tests/RetainedRuleChecks.cs)核對重導、非標準設定檔、待更新與封存的停用原因。[排除案例](tests/ExclusionPatternChecks.cs)涵蓋加入、解除、清單回讀、CLI、整個資料夾及單項授權。以可能符合的後代保護資料夾，模式不展開成磁碟清單。禁讀、專案位置及執行目標仍是字面路徑。

**G1 GUI 操作**　以[監控樣本](tests/StatusSettingsChecks.cs)、[報告回讀](tests/GuiReportChecks.cs)及[兩個預設專案](tests/DefaultProjectChecks.cs)核對設定、快照、串流、歷史範圍、掃描入口、更新失敗及同名檔保護。測試使用合成資料與隔離目錄，沒有下載更新或執行移除。

**U1 權限**　[隔離測試](tests/SystemCleanupElevationChecks.cs)以一般權限視窗、合成 Windows Temp 與 NVIDIA OTA 樣本、模擬授權及回收憑據核對單一目標、禁讀、排除、兩份更新佇列、額外確認、失聯和重送。若已可能送出許可且結果不明，本次程序會鎖住管理員回收。主窗不重建復原憑據。檔案與目錄核對的是身分、範圍及中繼資料，沒有比對全部檔案的內容雜湊。真實 UAC、跨權限通訊、Shell 回收與 Windows 資源回收筒復原待同版實機驗收。

**設計差異與附加限制。** 上游 `clean`、`purge` 可永久刪除，本機一般清理與專案清理維持回收。安裝包專用入口都只選 MSI，本機另查已知下載位置、2 GiB 上限和資料庫欄位。更新採用經核對的 MSI，無 Git 快轉、套件管理器提示或可攜版原位更新。自我移除保留個人紀錄，沒有上游的 PATH、設定與快取移除預演。CLI 尚缺 `analyse` 別名、相對分析路徑、逐命令說明、完整版本環境資訊、逐步日誌與自動產生的清理預覽文字檔。保留安全限制與發行方式，需變更時另行評估。

<a id="release-gaps"></a>

## 正式驗收缺口

| 項目 | 目前有的證據 | 尚需取得或核對 |
| --- | --- | --- |
| 新版實機行為 | 原始碼及隔離樣本可回查 [檔案操作](tests/AnalysisFileActionsChecks.cs)、[維護](tests/ParityMaintenanceChecks.cs)、[Node 快取](tests/NodeCacheChecks.cs)、[命令列](tests/CommandChecks.ps1) 和 [啟動器](tests/LauncherChecks.ps1)。 | 新版 GUI、Windows Shell、UAC、Steam、npm、pnpm、傳遞最佳化及實際更新或自我移除，須逐項核對同版真實證據。 |
| 同機重測 | 已有 [重測機制](lab/README.md#同一台原機的單次完整重測)。舊批次 13、24、9 行的三段紀錄含兩次中斷，客體最後顯示授權到期。 | 保留原機、原磁碟、三個鎖和原始回執。查證有效授權、首次預約前獨立留存的完整基線、核准文件及摘要。未具備前不得啟動或重跑。 |
| 正式簽章 | [建置流程](.github/workflows/build.yml) 已有簽章參數，未簽章候選版只供評估。 | 核實可信憑證、受控 Windows 執行環境、`LOCALSWEEP_SIGNER`、`LOCALSWEEP_SIGNING_RUNNER`，回讀 EXE 與 MSI 的可信簽章和時間戳。 |
| 發布 | 已有 [驗證及發布流程](.github/workflows/release.yml)。 | 核對同提交、同批正式套件、同機同次執行 ID、版本、全部摘要及單次完整 33 行。不得拼接或沿用換批前結果。通過並取得發布授權後才處理標籤、人工審批與四個公開資產的下載核驗。 |

維護參考 [Microsoft 的 UAC 操作指引](https://learn.microsoft.com/en-us/windows/win32/uxguide/winenv-uac)，需要提升權限的按鈕顯示盾牌。重複檔參考 [dupeGuru 保留參照檔](https://github.com/arsenetar/dupeguru/blob/master/help/en/results.rst) 及 [Czkawka 偏好資料夾討論](https://github.com/qarmin/czkawka/discussions/680)，指定保留檔後才開放其餘副本核對，避免自動猜測要刪哪一份。

## 既有階段與核對依據

原始對照以 [Mole Windows 11b3332](https://github.com/tw93/Mole/blob/11b333259730142e9ae6ef906a1fad386c184d1e/README.md) 與 LocalSweep 1.0.0 候選版為起點。保留階段編號供查找，以下行為與連結已按本頁頂端的 1.0.1 工作版及 [上游差異](https://github.com/tw93/Mole/compare/11b333259730142e9ae6ef906a1fad386c184d1e...55f36feed45af8dccee4dad237634c8d1a64187b) 更新。隨附分析引擎固定為 [V1.48.0-windows](engine/NOTICE.txt)。

以下只涵蓋 Windows。測試名稱及檢查方法用於回查，既有結果僅適用於各自的版本、樣本和執行環境。

| 階段與上游項目 | LocalSweep 的入口與結果 | 差異與驗收依據 |
| --- | --- | --- |
| 13 · [clean](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/clean.ps1) 使用者暫存、記錄、錯誤報告 | 進階清理查已知位置，選取、顯示原因、演練後回收 | 一般需超過 7 天。WER 同份報告中有活動或讀取不全就保留。驗舊檔、新檔及同目錄兩筆回執時間。 |
| 13 · 瀏覽器 | Chrome、Edge 與部分測試通道、Firefox、Brave、Vivaldi、360、夸克等 | 只查明確快取位置。驗設定檔鎖和帳密、Cookie、擴充套件狀態隔離。 |
| 13 · 應用與開發工具 | Office、Discord、VS Code、JetBrains、Cursor、Trae、Qoder、Docker 記錄等 | 共享套件、更新中資料及無法認定用途的快取保留。不清空 Docker 資料。npm、pnpm 的永久操作只在進階快取。詳見[規則表](src/ExtendedRulesCatalog.cs)。 |
| 13 · 遊戲平台與 `--game-media` | Steam、Epic、EA、Ubisoft、Battle.net 等快取。錄影、重播、截圖另選 | 媒體需超過 90 天。驗未選用與 89 天樣本均不納入。 |
| 13 · `--gpu-shaders` | 進階清理另選顯示卡快取 | 含 DirectX、Vulkan 等已知位置。顯示卡更新工作和驅動封存保留。瀏覽器自己的 GPU 快取屬瀏覽器。 |
| 13 · `--system` | 額外列出 Windows Temp、輪替 CBS、系統 WER、GOG 等 | 管理員加上額外同意才可執行。Windows Update 下載保留。普通預覽的系統項目仍僅分析。Windows Temp 是本機額外允許的有限規則。 |
| 13 · [保護路徑](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/core/base.ps1#L701-L709) 與 `--whitelist` | 排除整棵子樹，若有後代被排除，整個目錄不能回收 | 測 Microsoft 憑證、金鑰及 Start Menu 完整區段與相似名稱。有保存選項，預設記憶體。 |
| 14 · [purge](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/purge.ps1) 與 `--paths` | 進階清理選專案建置產物，設定內管理常用位置。內建 12 個可能根目錄 | GUI 可一次掃描所有已存位置，未儲存時可一次查所有可用預設根。最多向下四層。拒絕磁碟根、連結、追蹤檔、鎖定與無法確認的狀態。 |
| 14 · 專案產物 | 16 種目錄另加專案直屬 `*.log`，清單如下 | 需有專案標記、內容證據與使用狀態檢查。驗混入原始碼、目錄變更與排除後代。[辨識](src/ProjectRules.cs) ／ [保護](src/ProjectRulesGuards.cs) |
| 15 · [uninstall](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/uninstall.ps1) 清單、查詢、排序、重掃、批次 | 應用程式 → 完整解除安裝。CLI 的 `--list`、`--rescan`、`--dry-run` 都讀取清單，批次演練在視窗執行 | 先核准每個身分。程式不執行任意登錄指令。取消只停止等待與後續項目，失聯後同工作階段禁止重送。 |
| 15 · MSI | [兩種入口](src/AppsWindows.cs)核對本機唯一登錄、名稱、發行者、版本與保護清單 | 一般入口交給 Windows。完整入口等待並回讀。舊 Server 客體只驗 LocalSweep。Windows 11 測試另含指定的 7-Zip 及殘留，須依當批回執判定。 |
| 15 · EXE、Steam、商店 | [EXE](src/RemovalExecutable.cs) 限可確認路徑、原廠簽章、發行者及參數。[AppX](src/RemovalPackages.cs) 限目前帳戶可卸載的 Store 主套件 | [Steam](src/RemovalSteam.cs) 限已核實的用戶端和遊戲身分。禁止任意靜默參數和跨帳號移除。無法確認時請使用 Windows 設定。Steam 交接仍缺同版客體的實測證據。 |
| 15 · 剩餘安裝目錄 | 重新讀取登錄與安裝位置，檢查原目錄身分、共用關係及內容，另選同磁碟殘留回收 | 只交接可證明獨占的指定暫存或記錄。未知內容、遊戲存檔和共用目錄均保留。[測試](tests/RemovalChecks.cs) |
| 16 · [optimize](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/optimize.ps1) 診斷 | 系統維護提供磁碟健康、啟動項計數、離線更新盤點及 DISM CheckHealth | 可勾選依序執行，提權逐項確認。更新清單可能過時。這裡沒有自動安裝更新或 DISM 修復。 |
| 16 · 網路及系統檔 | 重新整理 DNS、清除 ARP、SFC 掃描與修復 | [固定指令](src/MaintenanceCommand.cs)，未確認、權限不足或結果不明會阻擋後續變更。SFC 和 ARP 僅驗命令與保護條件。 |
| 16 · 磁碟最佳化 | 系統磁碟由 Windows 決定方式，其他分割區只對核實的健康 NTFS 或 ReFS SSD 提供 ReTrim | 核對電源、磁碟與卷身分。成功回讀同卷健康狀態只能證明指令完成，無法證明加速。 |
| 17 · [status](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/status.ps1) 與[程序警示](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/cmd/status/main.go) | 即時監控可暫停、繼續，含程序、各核心、記憶體、容量、讀寫、網路、供電及開機時間 | 健康分數有計算說明，缺數據不評分。測 PID 重用、暫停和資料缺失。 |
| 17 · 串流 | `status --json` 或 `status --watch --interval=2s`，只有串流可調整 `--proc-cpu-threshold`、`--proc-cpu-window`、`--proc-cpu-alerts=false` | 支援 ms、s、m、h 單一單位。每行一筆 JSON。約需半秒取樣，短間隔以實際取樣速度為準。測管線接收兩筆再關閉。 |
| 18 · [installer](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/installer.ps1) | 預設 Downloads 直屬、建立及修改至少 14 天的 MSI，驗資料庫與檔案身分 | 和上游一樣先看前 4,096 項，最多取 128 個候選。另保留 30 天的深層掃描支援 EXE、AppX 等。 |
| 18 · [analyze](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/analyze.ps1) | 首頁總覽、空間分析、資料夾下鑽、大檔、重複檔、分布圖、JSON。手選項目可另行回收復原 | 不對應終端快捷鍵。手選限可驗證的個人資料範圍，分布圖與大型檔案可分別核對至多 128 項，重複副本另有批次流程。任意磁碟上的檔案不能直接移動。 |
| 18 · [history](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/history.ps1) | 工作階段內可復原。可選擇保存操作報告，`history --limit 20` 可指定 1 至 200 筆，GUI 可匯出 | 既有歷史只能查閱，不能從 JSON 重建回收憑據。舊版 Mole 設定及歷史不自動匯入。 |
| 18 · [update](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/update.ps1) | 查公開正式版，使用者確認後下載，核對 SHA-256、產品和版本，再經同意交給 Windows Installer | 不更新 Mole 本身。尚無真實較新版升級證據。建立新版需檢查相依、更新 ProductCode、維持 UpgradeCode、同步發行規則及升級測試。 |
| 18 · [remove](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/bin/remove.ps1) | 移除本機相符的 LocalSweep 安裝版，需手動確認 | 不刪除可攜版、其他軟體、個人紀錄或 Mole。自我移除按鈕未作真人互動測試。 |
| 18 · [命令入口](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/mole.ps1) | 無參數進 GUI。提供 `--help`、`--version`、`--debug`、`--out` 和 `--gui` | 命令列為唯讀報告，JSON 欄位、除錯資訊和退出方式依本機程式設計。未複製 shell 別名、原版逐行日誌與無人值守寫入。 |

<a id="clean-rules"></a>

### 清理規則逐項核對

下列 38 組按原版五份清理腳本中的清理函式列出。點選項目可開啟固定提交的對應函式。比對本機的[一般規則](src/RuleCatalog.cs)、[額外規則](src/ExtendedRulesCatalog.cs)、[執行前檢查](src/ExtendedRules.cs)與[樣本斷言](tests/ExtendedRulesChecks.cs)。此表屬於程式碼對照，沒有把檔名相似或規則存在算成實機成功。

「有限」表示可回收其中已核實的項目。「另選」表示還須開啟範圍或提高權限。「保留」包含僅盤點和直接跳過的受保護位置。[上游一般與專案清理](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/README.md#L122-L126) 可永久刪除。LocalSweep 的一般與專案清理只交給 Windows 回收，無永久刪除後備操作。獨立的「進階快取」會永久清除，預設不選，每次只確認一項。

| 原版入口 | 本機處理 | 可處理的範圍或保留原因 |
| --- | --- | --- |
| [使用者 Temp](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/user.ps1#L22) | 有限 | 指定暫存副檔名與天數。可辨識的本機 TEMP 重導只提示設定，不因重導接納其他位置。 |
| [WER 及 CrashDumps](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/user.ps1#L68) | 有限 | 檢查同份報告是否仍有活動。部分檔案、類型或目錄保持原狀。 |
| [Squirrel 更新暫存](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/user.ps1#L121) | 保留 | 提示改由原程式管理。 |
| [Electron 更新暫存](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/user.ps1#L160) | 另選 | 有 pending 目錄即保留，與安裝檔天數分開。只允許確認已安裝的同名同版且無其他待更新內容的超過 30 天的 installer.exe。 |
| [使用者記錄](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/user.ps1#L179) | 有限 | 限已知 Temp、Roaming 及指定產品的記錄位置。 |
| [瀏覽器](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/caches.ps1#L22) | 有限 | Chrome 正式、Beta、Canary，Edge 正式、Beta、Dev，Brave、Vivaldi、360、夸克、BrowserOS、Firefox、Opera。限制已知設定檔位置。含 Cache\Cache_Data 的非標準 Chromium 設定檔只提示保留。 |
| [飛書、Lark](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/caches.ps1#L89) | 有限 | 依使用者設定檔和分區辨識指定快取，不清除帳號目錄。 |
| [應用程式快取](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/caches.ps1#L122) | 有限 | Discord 各通道、Vesktop、Slack、Teams、Cursor、Windsurf、Obsidian、Notion、Kiro、CodeBuddy、Qoder、Trae、T3 Code、QQ、剪映、CapCut 等。按程序與鎖定狀態攔截。 |
| [顯示卡](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/caches.ps1#L246) | 另選 | NVIDIA、AMD、Intel、DirectX、Vulkan。回收前提示重新編譯。 |
| [Office](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L22) | 有限 | Wef、Templates、Word、Excel、PowerPoint 暫存。保留 Outlook 離線通訊錄。 |
| [OneDrive](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L59) | 禁讀 | 安裝日誌雖有規則，OneDrive 路徑段會被同步保護阻擋。 |
| [Google Drive](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L76) | 有限 | 只處理 DriveFS 記錄與直屬暫存。 |
| [Adobe](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L105) | 有限 | 媒體、波峰和 Camera Raw 等指定快取。保留 Team Projects。 |
| [Autodesk](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L135) | 有限 | 在指定版本目錄下找 Cache。 |
| [遊戲平台](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L160) | 有限 | Steam、Epic、EA、Origin、Ubisoft、Battle.net 和另選的 GOG。排除遊戲庫與存檔。 |
| [遊戲媒體](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/apps.ps1#L317) | 另選 | 顯示卡錄影、Game Bar、OBS、Medal、Overwolf、Outplayed、Steam 螢幕擷取與指定遊戲記錄。 |
| [Node 套件管理](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L245) | 另選／保留 | 一般規則只分析。進階快取限 Program Files 的標準 npm 9–11 或 pnpm 10。遇排除重疊、使用中、位置或格式不符就保留。Yarn、Bun 不執行清除。 |
| [Node 建置](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L292) | 有限 | node-gyp、Electron、TypeScript。 |
| [uv](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L359) | 保留 | 只辨識預設位置，不執行 uv 清理命令。 |
| [Python](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L445) | 有限 | pip 僅核對 [HTTP 快取的五層分桶](https://github.com/pypa/pip/blob/25.0.1/src/pip/_internal/network/cache.py#L55-L67)及[檔名鍵格式](https://github.com/pypa/pip/blob/25.0.1/src/pip/_vendor/cachecontrol/caches/file_cache.py#L95-L103)、wheel 副檔名。另有 pyenv、Poetry 與 Conda 暫存。另在專案規則檢查 pytest。 |
| [.NET](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L496) | 有限 | NuGet v3 指定資料檔與 MSBuild 暫存。保留共用套件及外掛。 |
| [Go](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L531) | 另選 | 預設模組下載只統計大小。限定 [Go 建置格式](https://github.com/golang/go/blob/go1.24.0/src/cmd/go/internal/cache/cache.go)的舊 `-d` 資料檔，核對位置、分桶、內容摘要與使用狀態。沒有執行工具清除。 |
| [mise](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L571) | 保留 | 開啟開發工具與套件後，可查看預設快取的容量。 |
| [Rust](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L662) | 有限 | 處理 Rustup 預設下載位置。保留 Cargo 共用套件，不從環境變數擴大範圍。 |
| [Docker](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L753) | 保留 | 上游也不自動 prune 建置快取。本機可另外預覽 Docker 日誌及盤點 Docker、WSL 虛擬磁碟。 |
| [雲端工具](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L764) | 有限 | gcloud 記錄。Terraform 共用外掛只辨識。 |
| [Elixir](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L787) | 有限 | Hex 快取。保留安裝的工具。 |
| [Haskell](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L812) | 有限 | Stack 快照下的暫存檔。 |
| [OCaml](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L838) | 有限 | Opam 下載和指定 repo 快取。 |
| [編輯器](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L864) | 有限 | Code、Insiders、C++ 工具、Zed、Sublime Text、Atom 的指定位置。 |
| [IDE](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L929) | 有限 | Visual Studio 元件和圖像快取、JetBrains 的 caches 與 index。 |
| [GitHub CLI](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L966) | 保留 | 只統計第一層逾 7 天的 JSON 大小，不讀內容或回收。 |
| [AI 命令列舊版](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/dev.ps1#L1313) | 另選／保留 | 以固定安裝位置和更新狀態辨識舊版，Claude、Codex、Cursor Agent 與 Copilot CLI 僅查看。無法核實時不推論可淘汰版本。 |
| [Windows 記錄](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L23) | 另選 | 系統 WER、指定暫存和已輪替的 CBS 記錄。保留使用中的 CBS.log。 |
| [MSI 記錄](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L52) | 有限 | 已知暫存位置中至少 30 天的 MSI 記錄。與下載目錄的 MSI 套件分開。 |
| [NVIDIA 安裝封存](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L124) | 保留 | 識別預設驅動封存根，不判定整個目錄可回收。 |
| [NVIDIA 更新檔](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L216) | 另選 | 第 20 階段可手選並核對兩份佇列、閒置及內容。釘選或無法確認的工作保留。 |
| [傳遞最佳化](https://github.com/tw93/Mole/blob/55f36feed45af8dccee4dad237634c8d1a64187b/lib/clean/system.ps1#L356) | 另選 | 「系統維護」盤點含未釘選的已完成及分享中項目。「進階快取」可另經單項 UAC 及確認後清除已完成且未釘選的項目。有任何排除項或設定不可讀就停用。上游清理還涵蓋分享中狀態。 |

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

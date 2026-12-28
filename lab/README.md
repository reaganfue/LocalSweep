# Windows 11 離線客體驗證

## 先核對現場

一般建置不啟動虛擬機。請勿在實體主機啟動 `LabStart.ps1` 或 GuestProbe。主機只負責檢查檔案、準備光碟與接收序列輸出。請將評估媒體、應答檔、客體密碼、序列記錄與虛擬磁碟留在受控的本機目錄。

先讀取本機 `artifacts/Windows11Lab.md` 和 `artifacts/Windows11Lab.json`。兩者留在本機，不隨原始碼發布。以登記為準，遺失或衝突時檢查現場，禁止自行補建。查看現有客體、`setup.log` 和 `attempt.lock`。已經有指定客體時，不要再呼叫 `New-Lab.ps1`。安裝中斷應先檢查目前的客體、啟動裝置及安裝畫面。**每台客體只接受一次完整測試預約。** 下方列出兩種須保留原始失敗證據的補測條件。 沒有完整測試回執或出現失敗時，不自動重試、不新建替代客體。若需再次測試，先釐清原因及授權。

以 PowerShell 7 從儲存庫根目錄執行。以下示例中的磁碟、路徑及識別碼須對應實際受控環境。使用 VMware Workstation 16.2 的工作站入口啟動，以便建立實驗性虛擬 TPM。客體需符合 Windows 11 硬體要求，啟用 UEFI、安全開機、TPM 2.0、4 個虛擬 CPU 和 4 GB 記憶體。使用專屬的 72 GB 稀疏虛擬磁碟。容量按使用量增長。禁止掛接實體磁碟、共用資料夾、網路、USB、剪貼簿、拖放及 VMware Tools。機名以 LS 開頭。只有該機的 C 槽 LocalSweepLab 允許執行破壞性案例。

### 先做唯讀盤點

```powershell
. ./lab/LabHardware.ps1
$binding = Get-RegisteredLab
if (!$binding) { throw 'Check local registration before any action' }
Get-LabResources $binding.LabRoot | Format-Table Machine,System,State,DiskBytes,Media
```

這會同時檢查指定實驗室及本專案 `artifacts` 裡的客體目錄，列出原始安裝來源、虛擬磁碟檔案總長度、安裝與預約狀態。與 VMware 畫面核對時，同一個目錄的多個 VMX 可能使用同一組磁碟。偵測到既有 Windows 11 或無法識別的實驗室時，建立腳本會先停止。舊 Server 安裝不能當作 Windows 11。結束時應分列必須保存的回執、可沿用的映像與不再需要的磁碟，取得授權後才清理。不可因一次測試結束就刪除另一台仍掛載的媒體。

## 媒體與套件

- 經授權的 [Microsoft Windows 11 Enterprise LTSC 2024 評估版](https://www.microsoft.com/en-us/evalcenter/download-windows-11-enterprise) 英文 x64，組建 26100.1742，索引 1。此批原始 ISO 長 5,112,850,432 位元組，本機 SHA-256 為 `67CEC5865EAA037A72DDC633A717A10A2BED50778862267223DDB9C60EF5DA68`。此值用於識別此次下載，沒有另取得廠商公布的同版雜湊。
- 基線使用 `artifacts/build-v1805/release/LocalSweep-1.0.0-win-x64.msi`，SHA-256 為 `702DD2D099489F6171B0571EA411AEFFDDA99F88906994F859D8B6F2FBAE8526`。這是歷史候選包，重建無法代替。
- 第三方樣本為 [7-Zip 26.06 x64 官方 MSI](https://github.com/ip7z/7zip/releases/tag/26.06)，檔名 `7z2606-x64.msi`，放在 LabRoot 根目錄，SHA-256 為 `6DC822569E777D9A3ECD5FFCBC22B55600AF87E6C5D9810A64E8566CF5A4AF9F`。只在隔離客體安裝及解除安裝。
- 本批目錄為 `artifacts/build-<BuildId>/release`，包含 1.0.1 的 ZIP、MSI、manifest.json、SHA256SUMS.txt。使用同批 `app`。若來自 CI，先比對核准的摘要及四個檔案，從原 ZIP 完整解壓到該批全新的 `app`，並核對同一版本的原始碼。不得為測試重建主程式或 MSI。若主程式、測試程式中的組件不一致，腳本會拒絕啟動。

## 僅限首次建置全新客體

只有尚無客體、已獲授權建立且已確認評估條件時才執行下面一段。沿用已下載的 ISO。`-UnattendedBoot` 會另建本機開機副本，選用該映像內微軟提供的 `efisys_noprompt.bin`，不修改原 ISO，也不略過硬體檢查。原檔和副本合計約 10.23 GB。其他映像版本不得沿用此參數。

```powershell
$lab = 'D:\LocalSweepLab-example'
$hash = '67CEC5865EAA037A72DDC633A717A10A2BED50778862267223DDB9C60EF5DA68'
./lab/New-Lab.ps1 -LabRoot $lab -Iso "$lab\Win11LTSC.iso" -IsoHash $hash -AcceptClientEvaluation -UnattendedBoot -Start
```

## 沿用同一客體實測

安裝時先核對同一台已登記的虛擬機、獨立稀疏磁碟、原始設定及開機媒體。若本機已有 `disk-observation.json`，請保留原檔，核對交接紀錄上的摘要。僅在首次安裝且尚未記錄時，由下列程序讀取使用中的 19 個磁碟分檔，建立一次性觀察檔。勿把本機摘要當作第三方簽證。

```powershell
. ./lab/LabHardware.ps1
$binding = Get-RegisteredLab
$work = Join-Path $binding.LabRoot $binding.Machine
$record = Get-ClientDiskObservation | ConvertTo-Json -Depth 4
$stream = [IO.File]::Open("$work\disk-observation.json",'CreateNew','Write')
try { $stream.Write([Text.Encoding]::UTF8.GetBytes($record)) } finally { $stream.Dispose() }
Get-FileHash -LiteralPath "$work\disk-observation.json"
```

安裝完成後須有 `setup.log` 的 ISOLATED 和 READY，並等待客體自行關機。以下命令僅供已授權的受控測試。不要對暫停中、安裝未完成或已經測試過的客體執行。

```powershell
. ./lab/LabHardware.ps1
$binding = Get-RegisteredLab
$lab = $binding.LabRoot
$machine = $binding.Machine
$build = 'v2201'
# 先核對原機關機、VMware 退出記錄、19 個分檔和磁碟來源。
# 兩個值分別取自先前保存的觀察檔摘要及本次正常關機後核准的描述檔摘要。
$observation = '<verified-observation-sha256>'
$descriptor = '<verified-stopped-descriptor-sha256>'
./lab/Invoke-Lab.ps1 -LabRoot $lab -Machine $machine -BuildId $build -ObservationHash $observation -DescriptorHash $descriptor -Start
# 待測試客體關機後，只讀取證據
./lab/Test-Lab.ps1 -LabRoot $lab -Machine $machine -BuildId $build
```

若 7-Zip 安裝尚未開始便出現 Windows Installer 參數說明，須保留首次回執及鎖檔。只在已核對同一機器、原本套件、失敗原因及正常關機後，才可在授權下以 `-ContinueThird` 指定原執行 ID，並提供兩個已核對的磁碟摘要和 `-StoppedReceiptHash` 指定的停機後原回執摘要。若安裝說明視窗使結束訊息缺失，須核實逾時原文及客體完全停機，僅供補測，不推定首次程序正常結束。這個例外只允許在前 12 行全部符合、第三方安裝逾時且客體內未留下安裝證據時，單次接續第三方案例與其後測項。不得重送已完成的升級及移除。以 `Test-Lab.ps1` 加 `-Supplement` 分別核對兩份回執，分段結果不符合正式發布的單次完整回執要求。

若第二段已完成系統暫存復原，但專案樣本在根目錄檢查被拒絕，須另核對第二份完整原始回執、停機及客體內的解除安裝證據。這個情況只可接續專案、分析與安裝檔三案。以 `-ContinueProject` 指定第二次執行識別碼及 `-ProjectStopHash` 指定第二份回執摘要，同時提供原來的 `-ContinueThird`、`-StoppedReceiptHash` 和本次核對過的磁碟摘要。每段使用不同的主客體鎖。僅用下列唯讀指令核對已存在的分段結果。

```powershell
. ./lab/LabHardware.ps1
$binding = Get-RegisteredLab
./lab/Test-Lab.ps1 -LabRoot $binding.LabRoot -Machine $binding.Machine -BuildId v2201 -Supplement
```

本機 1.0.1 未簽章候選包在同一台離線 Windows 11 Enterprise LTSC 評估機，分三段完成測項。保留兩次中斷及第三段完成的原始紀錄。客體顯示授權到期。DNS 快取筆數前後均為零。以上結果限這次環境與套件，不能用於單次正式發布驗收。

測試前檢查私有磁碟、原本的虛擬硬體、封裝與組件。建立唯一執行紀錄後，備份原 VMX，沿用同一路徑、TPM 和虛擬磁碟，只更換唯讀光碟和序列輸出。測試輸出必須依序出現 33 行，機名、執行 ID、整批清單摘要、MSI、基線及第三方檔案均須相符。升級後驗證九個檔案、舊版降級遭拒、GUI、移除本工具、第三方解除安裝和殘留復原、鎖定與權限、單筆、取消、衝突及百筆回收復原。另驗證客體的磁碟健康、DNS、磁碟最佳化、系統暫存、專案、分析及安裝檔。這些結果不延伸至其他系統版本、其他軟體或其他套件批次。

`Test-Lab.ps1` 未指定 LabRoot 時只讀取過去的 Windows Server 2025 回執，無法作為 Windows 11 證據。發布時將已核對的 Windows 11 完整序列記錄由維護者轉成 Base64，交給獨立審批的發布流程。未簽章、缺項、換檔或未核准的批次均不得發布。

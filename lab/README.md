# Windows 11 離線客體驗證

## 先核對現場

一般建置不啟動虛擬機。請勿在實體主機啟動 `LabStart.ps1` 或 GuestProbe。主機只負責檢查檔案、準備光碟與接收序列輸出。請將評估媒體、應答檔、客體密碼、序列記錄與虛擬磁碟留在受控的本機目錄。

先讀取本機 `artifacts/Windows11Lab.md` 和 `artifacts/Windows11Lab.json`。兩者留在本機，不隨原始碼發布。以登記為準，遺失或衝突時檢查現場，禁止自行補建。查看現有客體、`setup.log` 和 `attempt.lock`。已經有指定客體時，不要再呼叫 `New-Lab.ps1`。安裝中斷應先檢查目前的客體、啟動裝置及安裝畫面。**一般流程每台客體只接受一次完整測試預約。** 已用過的原機另見下方單次完整重測限制。 下方列出兩種須保留原始失敗證據的補測條件。 沒有完整測試回執或出現失敗時，不自動重試、不新建替代客體。若需再次測試，先釐清原因及授權。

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
- 本批目錄為 `artifacts/build-<BuildId>/release`，包含 1.0.2 的 ZIP、MSI、manifest.json、SHA256SUMS.txt。使用同批 `app`。若來自 CI，先比對核准的摘要及四個檔案，從原 ZIP 完整解壓到該批全新的 `app`，並核對同一版本的原始碼。不得為測試重建主程式或 MSI。若主程式、測試程式中的組件不一致，腳本會拒絕啟動。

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

## 同一台原機的單次完整重測

本機 v2201 的三次預約和三份原始回執都要保留。只有在同一登記客體、相同虛擬硬體和原磁碟已能安全回到首次測試前的 READY 狀態，且有當時獨立留存的完整內容證據、有效 Windows 授權和明確重測核准時，才可使用 `-Retest`。磁碟標頭、目前磁碟的雜湊、舊 VMX 備份或補測通過都不能單獨證明這些前提。未具備證據就停止。這個入口不復原磁碟、不清鎖、不處理授權，也不建立客體。不得直接啟動先前掛載測試光碟或指向歷史紀錄的 VMX。

1. 在與成功 main 建置同提交的乾淨原始碼，以新的 BuildId 保存該次已簽章的四件原檔於 `artifacts/build-<BuildId>/release`。從該 ZIP 取出原封不動的九檔到同層新建的 `app`，不要在本機重建取代。核對 GitHub 執行、提交、簽章者和 SHA256SUMS.txt。使用相同 .NET SDK 10.0.405 與支援此 SDK 組件的 PowerShell 7.6。實驗室從該批已驗證的 `app` 取得分析器，製作測試光碟前比對 Probe 與 `app` 的八個外部相依檔。封裝與實驗室各自只在新的輸入副本把文字 CRLF 轉 LF，核對 EXE 與 GuestProbe 內具名 LocalSweep.dll 的完整內容。交付檔案一律逐位元組檢查。
2. 在同一建置目錄、release 外，留存經核實的非空 `license-evidence.txt` 與獨立審核的 `retest-approval.json`，不得放入金鑰或密碼。核准人要查證授權、原機關機、完整基線來源、保留全部歷史及可安全復原的事實。核准文件是 UTF-8 無 BOM 的單一物件，最多 8192 位元組，以下欄位全為字串且各出現一次。以另外保存並經核准的文件原始位元組 SHA-256 作為 `-RetestApprovalHash`。程式只驗證綁定與條件，無法替人判斷文件來源可信，禁止就地對現況產生核准值。
   - `purpose` 固定為 `LocalSweep-1.0.2-clean-retest`，另有 `machine`、`buildId`、`commit`（40 位小寫）、`signer`（已核准的簽署憑證指紋，40 位大寫）。
   - `batch`、`observation`、`descriptor`、`licenseEvidence` 分別為 SHA256SUMS.txt、原 disk-observation.json、獲核准的停機磁碟描述檔、授權佐證的 SHA-256。這些和下列兩個欄位均為 64 位大寫十六進位。
   - `baseline` 必須來自首次測試預約前已留存的 lab.vmx、disk.vmdk、nvram、disk-s001.vmdk 至 disk-s019.vmdk **全部內容**。依此順序將各檔大寫 SHA-256、兩個空格、檔名和 LF 串成 UTF-8 無 BOM 清單，再取 SHA-256。`history` 同法依序納入 setup.log、disk-observation.json、before-run.vmx.backup、before-third.vmx.backup、before-project.vmx.backup，再依序納入 attempt.lock、third-attempt.lock、project-attempt.lock，每個鎖後緊接其指定的原始 log。原始檔的建立時間及既有磁碟觀察檢查仍須吻合。
   - `capturedAt`、`approvedAt`、`expires`、`licensedUntil` 為十位 UTC Unix 秒。基線擷取須早於首次鎖及核准，核准有效區間含起點、不含終點，終點不得晚於授權截止。
3. 僅盤點時不傳 `-Start`，這不代表可啟動。所有前提具備並另獲實測授權後，才能在原 Invoke-Lab 參數中使用新的 BuildId、獨立核准的兩項磁碟摘要，並同時指定 `-Retest`、`-RetestApprovalHash` 和 `-Start`。不可搭配補測。客體會在 Probe 前檢查 Windows 授權狀態和到期日。無法證明有效時中止。主機用固定 `retest-attempt.lock` 以 CreateNew 預約一次並保留 `before-retest.vmx.backup`。一旦預約，即使中斷也只能查證，不可換批次或執行 ID 重試。
4. 客體正常關機後，以同一 LabRoot、Machine、BuildId、`-Retest` 和原核准摘要執行 `Test-Lab.ps1`。核對歷史鏈、簽章、預約當時的核准時窗、光碟、測前設定及同一執行的完整 33 行。原始回執須為 ASCII、LF 或 CRLF 換行，Base64 不超過 16384 字元。發布端從首行取得機名和執行 ID，故須先在本機核對預約，再將同一份回執的原始位元組轉為 Base64，禁止重編碼、重排或拼接。這是本機回讀，發布仍須由既有工作流程另驗同提交、批次和回執，並完成人工審批。

`Test-Lab.ps1` 未指定 LabRoot 時只讀取過去的 Windows Server 2025 回執，無法作為 Windows 11 證據。發布時將已核對的 Windows 11 完整序列記錄由維護者轉成 Base64，交給獨立審批的發布流程。未簽章、缺項、換檔或未核准的批次均不得發布。

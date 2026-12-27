# LocalSweep

LocalSweep 0.3 是 Windows 11 x64 的繁體中文磁碟分析工具。選擇磁碟或資料夾後，可以依大小逐層查看空間分布，再檢視已知快取與暫存檔，並核對勾選的檔案是否已變更。

**本版只做預覽。** 勾選後會加總檔案大小，沒有刪除、移動或清空資源回收筒的操作。你可以用一般使用者權限執行。

## 從原始碼開始

需要 Windows 11 x64、[PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) 和網路連線。可用 Git 取得專案，或從 GitHub 下載 ZIP 並解壓縮。儲存庫不含預先建好的執行檔。

```powershell
git clone https://github.com/reaganfue/LocalSweep.git
Set-Location LocalSweep
pwsh -NoProfile -File .\Build.ps1
```

若使用 ZIP，直接在解壓縮後、含有 `Build.ps1` 的資料夾執行最後一行即可。

[建置腳本](Build.ps1) 首次建置會下載並核對 .NET SDK 10.0.405 與 Mole Windows 分析器的雜湊，並還原 Windows x64 執行套件。SDK 置於專案的 `.tools/`，套件位置依 NuGet 設定而定。腳本不修改系統 PATH。建置完成後，雙擊 `app\LocalSweep.exe`。程式自帶執行環境，移到另一台電腦時請複製整個 `app` 資料夾。

## 掃描與檢視

1. 在「磁碟概覽」選擇磁碟、按「選擇資料夾」或輸入完整路徑，再按「開始掃描」。第一次可先選一個小資料夾。
2. 在「空間分析」按大小查看本層項目，或切換到「大型檔案」。雙擊資料夾、按列上的箭頭或按 Enter 可重新掃描下一層。路徑左邊的向上按鈕可回上一層。
3. 在「清理預覽」按列上的「明細」，可複製完整路徑，查看分類、精確位元組數、本機建立與修改時間、入選條件和可能影響。這些資料取自掃描當時，查看明細不會改變勾選。
4. 勾選預設為空。「勾選此分類」加入目前顯示的項目，「取消勾選」清空所有分類的勾選。
5. 如需中斷，按「取消掃描」並等候掃描停止。重新整理磁碟容量會保留目前路徑。更換範圍、重新掃描或關閉程式會清空本次掃描結果。

### 清理複核

1. 在「清理預覽」勾選一筆或多筆候選，按「清理複核」查看跨分類清單。也可從左側開啟這一頁。
2. 輸入部分檔名、完整路徑中的一段文字或分類名稱。可搭配分類篩選，依掃描時的大小或修改日期排序。展開分類選單可看各類筆數與容量。「重設」會清除篩選並恢復預設排序，保留勾選。
3. 按「重新核對全部」。即使搜尋沒有命中，也會核對全部已勾選的檔案。核對只讀取檔案和必要上層目錄的屬性，不讀取檔案內容，也不會重新掃描整顆磁碟。
4. 完成後可按狀態篩選。按「明細」可看完整路徑、掃描時的屬性和狀態說明，或排除該檔案與所在資料夾。按列上的「取消勾選」會同步更新清理預覽。

| 狀態 | 含義 |
| --- | --- |
| 資料相符 | 大小、建立及修改時間與掃描時相同，仍符合候選規則 |
| 已變更 | 檔案大小、時間或類型不同，建議重新掃描 |
| 已不存在 | 核對時找不到原檔案或上層目錄 |
| 已略過 | 不符合範圍或規則，或遇到連結、系統或離線項目 |
| 無法確認 | 磁碟、權限或讀取錯誤妨礙判定 |

上方三個統計都以**掃描當時的大小**計算。「需要注意」包含相符以外的四種結果。原本勾選 400 B，其中一個 300 B 檔案後來變更，便會顯示 100 B 相符、300 B 需要注意。清單下方的小計只納入目前篩選結果。這些數字不能保證可釋放的容量，相符也不保證內容相同或檔案未被使用。

尚未完成核對時，相符與需要注意顯示「—」。取消或逾時會保留勾選，捨棄未完成的結果。變更勾選或排除清單後需重新核對。重新掃描或更換範圍會清空勾選和核對結果。關閉程式後不保留路徑、搜尋字詞或結果。

### 自訂排除清單

在「清理預覽」按「排除清單」，輸入或貼上完整路徑後按「加入排除」。也可以在候選「明細」直接按「排除此檔案」或「排除所在資料夾」。選取清單上的路徑，再按「解除所選排除」即可復原。變更立即生效，無須重新掃描。

- 路徑忽略英文大小寫，符合該路徑及其子層。例如排除 `C:\Temp` 不會影響 `C:\TempOld`。允許預先輸入尚未建立的路徑，不查詢檔案是否存在。請用磁碟代號開頭的完整路徑，不支援網路路徑或萬用字元。
- 排除只影響清理候選和試算。掃描仍會讀取這些位置，空間分析仍計入占用。解除排除後，恢復顯示的項目預設未勾選。若有其他排除路徑覆蓋該項目，仍會隱藏。
- **排除清單只存在記憶體中。** 換目錄、取消和重新掃描都會保留清單。關閉程式即清空，沒有設定檔。

### 清理預覽涵蓋哪些檔案？

只有所選範圍內、位於目前使用者 `%LOCALAPPDATA%` 下列位置，且建立和最後修改時間都已超過七天的檔案才會列入。預覽略過連結、系統及離線項目。

| 分類 | 相對位置 | 檔案範圍 |
| --- | --- | --- |
| 使用者暫存 | `Temp` | `.tmp`、`.temp`、`.log` |
| 錯誤傾印 | `CrashDumps` | `.dmp` |
| DirectX | `D3DSCache` | 著色器快取 |
| Chrome | `Google\Chrome\User Data\Default\Cache\Cache_Data` | 預設設定檔的網頁快取 |
| Edge | `Microsoft\Edge\User Data\Default\Cache\Cache_Data` | 預設設定檔的網頁快取 |
| Chrome 程式碼快取 | `Google\Chrome\User Data\Default\Code Cache\js` | JavaScript 快取 |
| Edge 程式碼快取 | `Microsoft\Edge\User Data\Default\Code Cache\js` | JavaScript 快取 |
| npm 日誌 | `npm-cache\_logs` | `.log` |
| pip 下載快取 | `pip\Cache\http-v2` | HTTP 回應快取 |
| pip 套件快取 | `pip\Cache\wheels` | `.whl` |
| NuGet 快取 | `NuGet\v3-cache` | `.dat` |

上述 11 類只比對表中位置，未涵蓋其他瀏覽器設定檔或自訂快取目錄。例如，下載資料夾裡的 `example.tmp` 會計入空間分析，但不會出現在清理預覽。即使列為候選，檔案仍可能在使用中或有診斷價值。

### 容量與隱私

- 占比以本次掃描已讀取的大小為分母。讀取不完整會標明狀態，無法計算時顯示「—」。系統保留空間、硬連結、壓縮與無法讀取的目錄都可能影響合計。勾選容量按檔案長度試算，不能當作實際可釋放空間。
- 掃描結果只留在記憶體。LocalSweep 不上傳掃描結果。Windows 可能把雲端掛載磁碟列為本機磁碟，掃描時其同步服務可能連線。只想分析本機資料時，請先確認磁碟名稱與路徑。
- 若掃描逾 30 分鐘或權限不足，可改選較小且可讀取的資料夾。若分析器驗證失敗，請比對建置腳本中的版本及雜湊，勿以未知來源的檔案替換。

## 開發與測試

[WPF 介面](src/MainWindow.xaml) 由 [視窗程式](src/MainWindow.xaml.cs) 協調。[Scanner.cs](src/Scanner.cs) 使用 Mole 的 JSON 模式分析磁碟，[Candidates.cs](src/Candidates.cs) 獨立判斷預覽候選。[ReviewPage.cs](src/ReviewPage.cs) 透過 [Revalidator.cs](src/Revalidator.cs) 核對勾選的檔案，由 [ReviewSummary.cs](src/ReviewSummary.cs) 統計結果。

重建前請先關閉執行中的 LocalSweep。在可開啟 Windows 視窗的環境執行下列命令。

```powershell
pwsh -NoProfile -File .\Build.ps1 -Test
powershell.exe -NoProfile -STA -File .\tests\Smoke.ps1
```

第一行執行核心與 WPF 測試後建置程式，第二行用 Windows UI Automation 操作打包後的程式。測試會在 `artifacts/` 保留隔離樣本及畫面，並讀取 `.tools/` 測試中斷與重掃。若要測試磁碟根目錄入口，可在第二行加上 `-Drive`，測試會在目前登入工作階段暫時把樣本目錄對應到空閒磁碟代號，完成後解除對應。

## 上游專案

LocalSweep 獨立開發，使用 [Mole Windows V1.48.0](https://github.com/tw93/Mole/releases/tag/V1.48.0-windows) 的原版磁碟分析器。請從 `LocalSweep.exe` 啟動。直接開啟 `engine\analyze.exe` 會進入上游工具的互動介面，具備本程式未提供的檔案操作功能。

上游分析器的來源與 GPL 授權請見 [NOTICE](engine/NOTICE.txt) 及 [LICENSE](engine/LICENSE.txt)。

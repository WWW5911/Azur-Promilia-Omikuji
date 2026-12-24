<p align="center"><img src="games/AzurPromilia.App/Resources/AppIcon/appicon.svg" width="128" alt="Azur Promilia Omikuji 圖示"></p>

<h1 align="center">Azur Promilia Omikuji</h1>

Windows 桌面工具。讀取《藍色星原：旅謠》歷史記錄畫面上的抽卡紀錄，統計保底和運氣，並可產生分享圖、匯出 CSV。

非官方粉絲專案，與遊戲開發商無關。程式只擷取遊戲視窗的畫面來辨識文字：不修改遊戲、不讀取記憶體、不攔截網路，也不會操作遊戲。紀錄都留在你的電腦。

![使用教學：開始讀取，在遊戲裡逐頁翻閱，聽到提示音就點下一頁](docs/images/tutorial.gif)

![總覽頁](docs/images/overview.png)

## 功能

- 讀取弦定觀測、羈點觀測、角色常駐、靈子常駐、新手觀測五個卡池的紀錄
- 顯示每個卡池的保底進度和距離保底的抽數
- 用七個等級標示整體、每個卡池、每一期的運氣
- 依抽卡時間累積存檔，重複翻同一頁不會重複記錄，更新前自動備份
- 產生分享圖，有淺色「藍花楹」和深色「夜」兩種配色
- 匯出 CSV
- 也讀得懂簡體中文的歷史記錄畫面（例如日服套用簡體漢化），紀錄一律以繁體中文存檔和顯示

## 使用方式

需要 64 位元 Windows 10 1809 以上。不用另外安裝 .NET，也不需要系統管理員權限。WebView2 執行階段是 Windows 11 內建，Windows 10 通常也已安裝。

1. 從 [Releases](https://github.com/WWW5911/Azur-Promilia-Omikuji/releases) 下載 `Azur-Promilia-Omikuji-v<版本>-win-x64.exe`，放在一個可寫入的資料夾再執行。檔案約 130 MB，沒有數位簽章，SmartScreen 可能會警告。
2. 遊戲以 16:9 執行，1080p、2K、4K 都可以。在遊戲裡打開 **機率說明 → 歷史記錄**。
3. 在程式的 **開始擷取** 頁按 **開始讀取**，再切回遊戲。
4. 從第 1 頁開始，一頁一頁點右下角的下一頁。**聽到提示音就可以翻下一頁**，辨識在背景進行，不用等它讀完。
5. 換卡池時點左邊的分頁，同樣從第 1 頁翻到最後一頁。五個卡池都翻完後，在程式按 **停止**。
6. 紀錄會自動存到 exe 旁邊的 `user_data`，**總覽** 和卡池頁面會即時更新。

![開始擷取頁](docs/images/capture.png)

翻頁時要注意：

- 程式只在遊戲視窗位於最前面時擷取畫面。
- 每一頁要停到提示音響起再翻。翻得太快，沒停住的那一頁會漏掉；翻回那一頁停一下就會補上。
- 有一頁讀不出來時，會發出另一個音效，活動紀錄也會寫出是哪一頁。翻回那一頁停一下就會重讀。
- 從哪一頁開始翻都可以，程式會讀畫面上的頁碼。但要翻到最後一頁，最舊的那幾筆才會完整。
- 遊戲的歷史記錄只保留最近 6 個月，並有約 1 小時的延遲。剛抽完看不到是正常的。

![卡池頁](docs/images/pool.png)

## 運氣怎麼算

### 等級

把同樣抽數下所有可能的結果做精確排名，再換算成標準差（σ）來分級。

| 等級 | 範圍 |
| --- | --- |
| 非酋 | −2σ 以下 |
| 非洲 | −2σ ～ −1σ |
| 微非 | −1σ ～ −0.5σ |
| 正常 | ±0.5σ 內 |
| 微歐 | +0.5σ ～ +1σ |
| 歐洲 | +1σ ～ +2σ |
| 歐皇 | +2σ 以上 |

- 每個卡池都看 5★，角色和靈子都算。
- 拿到的數量越多，排名越前面。數量相同時，最後一個越早出越前面。
- 「前 N% 歐」是同抽數下所有可能結果的理論排序，不是和其他玩家比較。程式不會上傳資料。
- 整體運氣是把各卡池的結果，依各自的期望數量加權合併。
- 抽數很少時也會算出等級，但結果只靠很少的獎勵決定。

### 規則和機率

| 卡池 | 5★ 基礎機率 | 機率提升 | 保底 |
| --- | --- | --- | --- |
| 弦定觀測、角色常駐 | 0.8% | 第 71–80 抽每抽 +2%，第 81–89 抽每抽 +8% | 90 抽必出 5★ |
| 羈點觀測、靈子常駐 | 1.2% | 第 61–70 抽每抽 +2%，第 71–79 抽每抽 +8% | 80 抽必出 5★ |
| 新手觀測 | — | — | 最多 30 抽，30 抽內必出 5★ |

- 限定池沒有歪：出的 5★ 一定是當期 UP。
- 同類限定池的保底會跨期繼承，出任何 5★ 就重置。
- 每 10 抽必出 4★ 以上。
- 新手觀測只顯示「已抽 n / 30」和 5★ 數量，不計算運氣，也不列入整體運氣。

這些機率來自上市時的公告與攻略整理，請以遊戲內 **查看詳情** 為準。用這些規則算出的綜合機率和公開數字相符：

| 項目 | 計算結果 | 公開數字 |
| --- | --- | --- |
| 角色池 5★ 含保底的綜合機率 | 1.716% | 1.716% |
| 靈子池 5★ 含保底的綜合機率 | 2.141% | 2.141% |

### 其他統計規則

- 最舊的一筆 5★ 顯示為「至少 N」，不計入平均，因為更早的抽數可能不在紀錄內。
- 卡池頁的活動列出每一期的結果，點活動名稱可以看該期的頁面。保底會跨期延續，所以每一期的期望值從這期開始時已墊的抽數算起。

## 分享圖

在左側選單開啟 **分享圖**，或在卡池頁按 **分享**、**分享運氣**。可以儲存 PNG 或複製到剪貼簿。

UID 預設不顯示。勾選後也只顯示遮蔽中段的版本，例如 `123********23`。

| 範本 | 尺寸 | 內容 |
| --- | --- | --- |
| 總覽 | 1920×1080 | 整體運氣，各卡池的保底和出貨歷程 |
| 運氣 | 寬 1080 | 運氣等級和在分布上的位置，可選整體、卡池或某一期 |
| 單池 | 寬 1080，高最多 1350 | 一個卡池或一期的數字和每次出貨的抽數 |

![總覽範本](docs/images/share-overview.png)

<p>
  <img src="docs/images/share-luck.png" width="49%" alt="運氣範本">
  <img src="docs/images/share-pool.png" width="49%" alt="單池範本">
</p>

## 資料夾

以下資料夾都建立在 exe 旁邊。搬動 exe 時，要連這些資料夾一起搬。

| 路徑 | 內容 |
| --- | --- |
| `user_data\<uid>_<卡池>.json` | 每個帳號累積的紀錄 |
| `user_data\backups` | 更新前的舊檔，每份留最近 10 個 |
| `user_data\changes` | 已存紀錄被新資料改動時，改動前後的內容 |
| `exports` | 匯出的 CSV 和分享圖 |

要還原備份時，先關閉程式，再把備份檔複製回 `user_data`，改回原檔名。

瀏覽器設定檔在 `%LOCALAPPDATA%\AzurPromiliaOmikuji`。第一次啟動時會解壓縮到 `%TEMP%\.net`。

## 開發

需要 .NET 9 SDK，並執行 `dotnet workload install maui-windows`。

```powershell
dotnet test tests\GachaKit.Core.Tests
dotnet test tests\AzurPromilia.Tests
dotnet run --project games\AzurPromilia.App
dotnet publish games\AzurPromilia.App -p:PublishProfile=Portable
```

最後一行會產生 `publish\AzurPromiliaOmikuji.exe`，發布時只需要這個檔案。

| 路徑 | 內容 |
| --- | --- |
| `games/AzurPromilia` | 藍色星原的卡池規則和歷史記錄畫面的讀取 |
| `games/AzurPromilia.App` | 程式本體，主題、圖示和提示音 |
| `src/GachaKit.*` | 共用框架：畫面擷取與辨識、紀錄合併與存檔、保底和運氣、介面、分享圖 |
| `tests` | 單元測試 |

### 文字辨識

- 有 GPU 時用 PaddleOCR 的 PP-OCRv6 small 文字行辨識模型，透過 ONNX Runtime 的 DirectML 執行；沒有 GPU 時改用 CPU，再不行則用 Windows 內建的文字辨識。
- 頁碼的藝術字用數字樣本比對，不靠文字辨識。樣本取自 4K 截圖，在 1080p、2K、4K 都驗證過。
- 稀有度依名稱的顏色判斷：橘色 5★、紫色 4★、灰色 3★。
- 畫面是簡體中文時，讀到的卡池、角色和靈子名稱會依 `games/AzurPromilia/Names/zh-hans.csv` 換回繁體中文，紀錄和繁體中文客戶端一致。簡體名稱取自 [BWIKI](https://wiki.biligame.com/ap/)。簡體中文畫面還沒用實際截圖驗證過，讀不出來時歡迎附上截圖回報。

### 發布

`.github/workflows/release.yml` 會在每次 push 和 pull request 時建置並測試。要發布新版時，提高 `Directory.Build.props` 的 `<Version>` 並推送到 `main`。如果這個版本還沒發布過，會建立 `v<版本>` 標籤和 Release，附上 exe 和 SHA-256，說明取自 `docs/release-notes/v<版本>.md`。版本有後綴（例如 `0.3.0-beta.1`）時會標為預先發行。

## 致謝

- [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) 的 PP-OCRv6 small 文字辨識模型，Apache License 2.0
- [RapidOCR](https://github.com/RapidAI/RapidOCR) 提供的 ONNX 版模型，Apache License 2.0
- [ONNX Runtime](https://github.com/microsoft/onnxruntime)
- 介面和分享圖沿用 [NTE Omikuji](https://github.com/WWW5911/NTE_Omikuji) 的設計

## English

Azur Promilia Omikuji is an unofficial Windows app that reads your own Azur Promilia pull history off the game's History screen, shows pity and luck for each banner and event, and makes share images and CSV exports. It only captures the game window to read its text: it does not modify the game, read its memory, intercept its traffic or click in it. Download the exe from Releases and run it; no installation or administrator rights are needed. Run the game at 16:9, open Probability → History, press Start reading in the app, and turn the pages one at a time, moving on when you hear the chime. A History screen in simplified Chinese, such as the Japanese client under a simplified fan translation, is read too, and its names are kept in traditional Chinese. Text is read by PaddleOCR on the GPU where available, falling back to the CPU and then to Windows OCR.

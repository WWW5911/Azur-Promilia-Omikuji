# GachaKit

從遊戲網路封包讀取抽卡紀錄的 Windows 桌面工具框架。從 NTE Omikuji 抽出和遊戲無關的部分；換一款遊戲時，只要寫封包解碼和卡池規則，擷取、存檔、分析和介面都由框架提供。

產出和 NTE Omikuji 一樣：一個 exe，不用另外安裝 .NET、Npcap 或 Python，資料都存在 exe 旁邊。

## 內容

```
src/
  GachaKit.Core      擷取、紀錄組裝、存檔、對應表、保底與運氣分析、多語系、自動翻頁（net9.0）
  GachaKit.App       Blazor 介面和整個 app 的狀態服務（net9.0-windows）
  GachaKit.Maui      MAUI 外殼：內嵌網頁資源的 WebView、一行設定好整個 app
samples/
  DemoGame           範例遊戲：卡池定義、封包解碼、對應表種子、介面文字
  DemoGame.App       範例遊戲的 exe（MAUI）
  DemoGame.Simulator 產生模擬封包紀錄，沒有遊戲也能測試
  demo_packets.jsonl 產生好的模擬封包紀錄
games/
  AzurPromilia       藍色星原：旅謠：卡池規則和 TCP 連接埠，封包解碼還沒寫
  AzurPromilia.App   Azur Promilia Omikuji（AzurPromiliaOmikuji.exe），藍色星原的紀錄工具，以藍花楹為主題
tests/
  GachaKit.Core.Tests  核心邏輯，用 DemoGame 的封包測試
  GachaKit.App.Tests   app 狀態和介面渲染（bUnit）
  AzurPromilia.Tests   藍色星原的保底機率和介面文字
```

## 先看範例

```
dotnet build
dotnet run --project samples/DemoGame.App
```

範例沒有真的遊戲。開啟後到 **設定 → 開發者工具 → 重播封包紀錄**，選 `samples/demo_packets.jsonl`，就會看到總覽、三個卡池、活動、保底和運氣。紀錄裡故意有一個還沒對應的獎勵，可以在 **設定 → 未對應的獎勵** 填名稱，試試對應表的流程。

發佈成單一 exe：

```
dotnet publish samples/DemoGame.App -p:PublishProfile=Portable
```

## 接一款新遊戲

建議直接複製 `samples/DemoGame` 和 `samples/DemoGame.App` 再改名，然後依序處理下面幾項。

### 1. 遊戲定義：`GameDefinition`

```csharp
public sealed class MyGame : GameDefinition
{
    public static readonly PoolDefinition Standard = new("standard", "Standard",
        new PityRule(90, RisesFrom: 73, SecondRankAt: 10, BaseRate: 0.006, RaisedRate: 0.06));

    // 放在卡池欄位之後：靜態欄位依宣告順序初始化。
    public static readonly MyGame Instance = new();

    public override string Id => "mygame";            // 會混進每筆紀錄的 UID，發佈後不要改
    public override string Name => "My Game Tracker";
    public override IReadOnlyList<PoolDefinition> Pools { get; } = [Standard];
    public override IReadOnlyList<RewardCategory> Categories { get; } = [new("character", IsTopRank: true)];
    public override IGameProtocol Protocol { get; } = new MyProtocol();
}
```

- **卡池 `PoolDefinition`**：`PityRule` 寫遊戲公告的保底和機率；機率每抽往上加、而且分好幾段時用 `Ramp`（例如 `[new RampStep(71, 0.02), new RampStep(81, 0.08)]`）；`BaseRate` 是 0 時只統計、不判定運氣。限定池有「歪了下次必中」時用 `LimitedAt` 和 `LimitedChance`。卡池分活動時設 `HasEvents`，每個盒子各自從第 1 頁編號時設 `SubPools`。
- **關注類別 `RewardCategory`**：玩家在意的大獎。`IsTopRank` 的類別用來計算出貨間隔和保底，`IsLimited` 用來計算限定保底。`LimitedVariant` 和 `BaseVariant` 讓同一個角色在自己的活動算限定、在別的活動算一般。
- **`Ranks`**：稀有度由高到低，預設 S、A、B。
- **`InferRewardType`、`InferCategory`**：遊戲出了對應表還沒收錄的新獎勵時，依 ID 格式和稀有度推測類別，新角色不用等人補表也會算進保底。
- **`Window`**：要支援自動翻頁時，填遊戲的程序名稱和「下一頁」按鈕位置（以設計解析度量測）。

### 2. 封包解碼：`IGameProtocol`

框架負責配對請求和回應、處理一次回傳好幾頁、重掃、漏頁和 UID。解碼器只需要做三件事：

| 方法 | 做什麼 |
| --- | --- |
| `ParseRequest` | 認出送出的「查詢第 N 頁」請求，回傳卡池和頁碼 |
| `DecodeResponse` | 從回應解出這頁的紀錄。回應有寫頁碼時一併回傳，漏封包時才不會錯頁 |
| `RowsPerPage` | 遊戲一頁顯示幾筆 |

可選：`UserIdCandidates`、`ServerId` 讀帳號和伺服器；`Reconcile` 在編 UID 之前修正紀錄，例如十連被分頁切開時把時間統一。

`PullRow.TimestampKey` 要放遊戲送來的原始時間，`Timestamp` 放 `yyyy-MM-dd HH:mm:ss` 的當地時間。不是花抽數得到的紀錄（例如每 10 抽送的獎勵）把 `CountsAsPull` 設成 false。框架不認得的欄位放 `Extra`，會跟著存檔。

TCP 協定可以用 `TcpStreamReassembler` 依序號組回資料流。

### 3. 找出封包格式

1. 在 **設定 → 開發者工具** 勾選「記錄所有 UDP 封包」。
2. 在 **開始擷取** 勾選「記錄封包」，開始擷取後在遊戲裡翻幾頁抽卡紀錄。
3. `debug_packets` 資料夾會有一份 `.jsonl`，每行是一個封包和它的十六進位內容。找出翻頁時送出的請求和收到的回應。
4. 寫好解碼器後，用 **重播封包紀錄** 反覆測試，不用每次開遊戲。測試也可以直接讀這份紀錄（`PacketLog.Read`）。

TCP 封包常有登入資訊，所以預設不記錄。遊戲走 TCP 時，在 `GameDefinition.LoggedTcpPorts` 列出遊戲伺服器的連接埠（不要列 443 這類網頁連接埠），記錄時就只會多記這些連接埠上有內容的 TCP，重播時會帶回序號，可以交給 `TcpStreamReassembler`。

### 3b. 讀取畫面：`IHistoryScreen`

封包加密、解不開的遊戲，可以改成讀取畫面：玩家自己翻歷史紀錄，app 每 0.2 秒擷取遊戲視窗（只在遊戲位於最前面時），表格停下來而且是沒看過的頁面時，才用 Windows 內建的文字辨識（OCR）讀取。不需要系統管理員權限，也不會操作遊戲。

在 `GameDefinition.Screen` 回傳一個 `IHistoryScreen`：

| 成員 | 做什麼 |
| --- | --- |
| `ProcessName` | 遊戲的程序名稱 |
| `TextLanguages` | OCR 語言，例如 `zh-Hant-TW` |
| `Locate` | 不用 OCR，只看像素：現在是不是歷史紀錄畫面、哪個卡池，並回傳表格的縮圖 |
| `ReadRowsAsync` | 讀這一頁的紀錄；有欄位沒把握就回傳 null，app 會在下一張畫面重讀 |
| `ReadUserIdAsync` | 可選，讀畫面上的 UID |

- **認頁**：靠表格縮圖（`ScreenThumbnail`），不靠 OCR。`ScreenPager` 依翻閱順序編頁碼：沒看過的表格就是下一頁，看過的就是那一頁，換卡池從第 1 頁重算。
- **位置**：依某個設計解析度量測，用 `ScreenLayout` 換算到實際視窗大小。
- **辨識**：Windows OCR 對短字串不穩定，同一格要用不同放大倍率、要不要二值化各讀幾次，再投票。`games/AzurPromilia/AzurPromiliaScreen.cs` 是完整的例子：名稱看顏色判斷星級，時間要符合格式才採用。
- **測試**：**設定 → 開發者工具 → 讀取截圖** 可以拿存下來的截圖測試讀取結果。
- **辨識引擎**：優先用 PaddleOCR 的 PP-OCRv5 文字行辨識模型，透過 ONNX Runtime 跑，有 DirectML 時用 GPU，否則用 CPU。它讀得準，每格讀一次就夠，一頁的格子會合成一批一次送進模型。模型載不起來，或遊戲語言不是中文、英文、日文時，才退回 Windows OCR，並改用多種設定投票。
- **模型**：`GachaKit.Screen.Windows` 建置時用 curl 從 ModelScope 下載 RapidOCR 轉好的 ONNX 模型，核對 SHA256 後嵌入，所以 repo 裡不放這個檔案，執行時也不用連網。下載失敗時建置照樣完成，只是那份 exe 會用 Windows OCR。模型來自 [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)，ONNX 版來自 [RapidOCR](https://github.com/RapidAI/RapidOCR)，兩者都是 Apache-2.0 授權。

### 4. 對應表和介面文字

遊戲專案內嵌這些檔案（見 `samples/DemoGame/DemoGame.csproj`）：

- `mappings.rewards.csv`：欄位 `id,type,rank,category,name.zh-hant,name.en`，可以再加其他語言的 `name.xx`。
- `mappings.events.csv`：欄位 `id,featured,name.zh-hant,name.en`。`featured` 寫這期的限定獎勵 ID，多個用分號隔開。
- `locales.zh-hant.json`、`locales.en.json`：至少要有每個卡池的 `pool.<id>` 和每個類別的 `category.<id>`。也可以覆寫框架的任何文字。

第一次執行時 app 會把對應表複製到 exe 旁的 `mappings` 資料夾，之後玩家可以自己編輯，不用等程式更新。

### 5. 外觀和額外頁面

- 在 app 專案內嵌 `webroot/game.css` 覆寫 `:root` 的顏色變數，或內嵌 `webroot/icon.svg` 換圖示。同名檔案會蓋過框架的檔案。
- `UseGachaKit(..., options => options.ExtraPages.Add(new ExtraPage("id", "nav.myPage", typeof(MyPage))))` 可以在側欄加入遊戲專屬的頁面。頁面元件注入 `GachaAppState` 取得資料。

### 6. exe 專案

```csharp
builder.UseMauiApp<App>().UseGachaKit(MyGame.Instance, "MyGameTracker");
public sealed class App() : GachaApplication("My Game Tracker");
```

`Platforms/Windows` 和發佈設定照抄 `samples/DemoGame.App`。

## 發佈

`.github/workflows/release.yml`：每次 push 和 pull request 都會建置並跑測試；push 到 main 時，如果 `Directory.Build.props` 的 `Version` 還沒有對應的 release，就發佈 `v<Version>`，附上單一 exe 和它的 SHA256。所以發新版就是改版本號。發佈說明取自 `docs/release-notes/v<Version>.md`，沒有這個檔案就自動產生。

CI 打包時帶 `-p:RequireOcrModel=true`，下載不到 PaddleOCR 模型就讓建置失敗，不會發佈一個悄悄改用 Windows OCR 的版本。

## 執行時的資料夾

都在 exe 旁邊：

| 資料夾 | 內容 |
| --- | --- |
| `user_data` | 每個帳號、每個卡池一個 JSON，累積合併；`backups` 保留每個檔案最近 10 份，`changes` 保留被新資料改掉的舊紀錄 |
| `mappings` | 獎勵和活動對應表，可以手動編輯 |
| `locales` | 介面翻譯覆寫檔，放同名 JSON 就會逐鍵覆寫 |
| `exports` | 匯出的 CSV |
| `debug_packets` | 封包紀錄 |

## 從 NTE Omikuji 帶過來的設計

- 擷取不需要安裝：內建 raw socket，需要時才透過 UAC 重新啟動並提權；有裝 Npcap 就可以不提權。
- 遊戲只顯示最近的紀錄，所以依 UID 累積合併，舊紀錄不會遺失。無法確認格式的紀錄不會覆蓋已存的資料。
- 沒抓到第 1 頁的擷取另外存檔，不合併，避免 UID 對錯。
- 運氣用公告機率精確計算排名，不用常態近似；共用保底時，活動的運氣從繼承的抽數算起。
- 自動翻頁把點擊訊息送到遊戲視窗，游標跳到按鈕再跳回來；按 Esc 或移動滑鼠就停止。

和 NTE Omikuji 不同的地方：存檔格式是框架自己的 `gachakit_history`，不是 NTE 的 v1 格式；成就、盲盒、分享圖、匯入其他工具的紀錄和線上更新對應表都是 NTE 專屬，沒有放進框架。

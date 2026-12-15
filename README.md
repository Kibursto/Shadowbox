# Shadowbox

把已經不再玩的 Minecraft 生存基地，連同地形和生活痕跡一起保存下來，不用開遊戲也能回去看看。

> 非官方工具，與 Mojang Studios 或 Microsoft 無關。

## 玩家快速開始

**需要**：Windows 10／11 64 位元；你的 Minecraft Java 版世界存檔；同一台電腦上裝過 Minecraft Java 1.21.8（要用它的客戶端 JAR 畫出原版材質，程式不附 Mojang 的素材）。不需要開遊戲，也不需要另外安裝 Godot 或 .NET。

1. **下載**：到 `dist/` 拿版本號最新的 `Shadowbox-Windows-x64-<版本>.zip`，**整個**解壓縮，雙擊裡面的 `Shadowbox.exe`（同一個資料夾的 `.pck` 和 `data` 要留著）。程式資料夾裡的 `使用說明.md` 就是這份 README，`說明文件\` 裡有錄製、光影等說明，程式裡的提示會指向那裡。光影（日夜、火把光）在 `lighting` 分支，打包成新版 ZIP 後才會有；0.14-recorded-only 還沒有。
2. **關閉遊戲裡的這個世界**，世界是 ZIP 的話先解壓縮。
3. **選世界**：按「選擇資料夾」，選裡面有 `level.dat` 的那一層，通常是 `%APPDATA%\.minecraft\saves\<世界名稱>`。
4. **選客戶端 JAR**：在「Minecraft 資源」按「選擇版本 JAR」，選 `%APPDATA%\.minecraft\versions\1.21.8\1.21.8.jar`（程式找得到的話會自動填好）。沒有選 JAR 也能看，但只有簡化的色塊，晚上也沒有火把光。
5. **選範圍**：按「以玩家最後位置為中心」（單人世界）或「以世界出生點為中心」，設定半徑（預設 64 格）；或自己輸入四角 X、Z。右邊會顯示幾個區塊和大約要用多少記憶體（播放錄製時的粗估）；估計超過 1 GB 時會變色，建議縮小範圍。
6. **按「選區原況」**：回到你的基地。生物、箱子、液體都照存檔的樣子擺著；有伺服器錄製時生物會動（見 [錄製版分支](docs/recorded-only.md)）。
7. **在 3D 視窗裡**：
   - 左鍵或右鍵拖曳旋轉、中鍵拖曳平移、滾輪縮放、WASD 移動、空白鍵／Shift 升降。
   - Tab 或 F1 把上方的工具列收成一行。
   - 「天氣」隨時切換晴天、下雨、雷雨、下雪。
   - 「時間」：日出／中午／日落／午夜按鈕、拖曳滑桿（00:00～24:00）、「時間流動」和速度。一打開是你離開世界時的時間，上方會短暫提示。
   - 「光影」：原版、柔和、暖色夜晚、高品質、高品質・電影感、不套用光照（全部照亮，不分日夜）。詳見 [光影](docs/lighting.md)。
   - 「光影效果 ▼」：陰影（含品質低／中／高）、植物擺動、水面、泛光、光束、薄霧，各自開關。高品質建議有獨立顯示卡。詳見 [高品質光影](docs/shaders.md)。

存檔全程唯讀，Shadowbox 不會改你的世界。下面是開發紀錄。

## 結構

| 路徑 | 內容 |
|---|---|
| `src/Shadowbox.Core/` | 快照產生器核心（C# 類別庫，唯讀存檔） |
| `src/Shadowbox.Cli/` | 命令列工具 `shadowbox` |
| `viewer/` | 桌面觀看器（Godot 4.7 .NET） |
| `docs/design.md` | 設計文件 |

## 開發

- 需要 Godot 4.7.2 .NET 版、.NET 8 SDK 或更新版本
- 觀看器：Godot →「匯入」→ 選 `viewer/project.godot`
- 命令列：`dotnet run --project src/Shadowbox.Cli -- <世界資料夾>`

授權：MIT

## M0 開發進度

已實作：讀取 Java 版世界的 level.dat（名稱、版本、遊戲時間、最後遊玩日期、天氣旗標），並唯讀盤點世界檔案，按地形、實體、玩家資料、進度和統計分類，列出檔案數與來源大小。支援維度子資料夾，略過符號連結，讀取失敗記錄於 `warnings`。

```sh
dotnet run --project src/Shadowbox.Cli -- "/path/to/world"
dotnet run --project src/Shadowbox.Cli -- "/path/to/world" --json
```

JSON schemaVersion 為 2，包含 `worldPath`、`scannedAt`、`metadata`、`totalBytes`、`files` 和 `warnings`。工具本身不寫入檔案；如需重新導向保存報告，請存至世界資料夾外。掃描時請先關閉世界。

NBT 使用 [fNbt 2.1.0](https://github.com/mstefarov/fNbt) 讀取，配置 64 MiB 配置量上限。缺少的選填欄位顯示為 null；損毀的 level.dat 會使 metadata 為 null，並在 warnings 說明原因，仍保留檔案盤點結果。

尚未解析區域檔案，因此箱子、告示牌、書、寵物數量與快照大小估計尚未實作；完整 M0 尚未完成。已以一份真實世界備份驗證：三份 level.dat（1.21.8 與 1.19.3）均成功讀取，掃描前後各檔案 SHA-256 一致。Godot 桌面盤點介面已測試。（以上是 M0 當時的紀錄；3D 觀看在後來的版本已經實作，見下面各節。）

驗證（需要 Python 3 與 .NET 8 SDK）：

```sh
python3 tests/smoke.py
# dotnet 不在 PATH 時：
DOTNET=/path/to/dotnet python3 tests/smoke.py
```

測試自行產生 gzip NBT 存檔，涵蓋世界資訊、缺少欄位、損毀資料、維度檔案分類、連結略過、來源內容不變及 CLI 錯誤碼。

## 桌面測試版

Windows x64 套件輸出至 `dist/`。解壓整個 ZIP 後執行 `Shadowbox.exe`，選擇包含 `level.dat` 的世界資料夾，即可查看世界資訊、檔案分類並匯出 JSON。世界 ZIP 需先另行解壓。詳見 [測試與建置說明](docs/desktop-test.md)。

桌面介面採用 Compatibility 渲染模式。已在 Linux Godot 視窗檢查中文顯示，並通過真實存檔的介面流程測試；Windows 原生體驗仍待測試。

### 0.2：四角選區

桌面介面可輸入四角 X/Z、選擇維度及全高度／自訂 Y，統計區域內實際方塊與方塊實體 ID 數量。JSON 報告包含範圍設定及未知資料覆蓋；詳見 [四角選區說明](docs/area-selection.md)。

### 0.3：3D 色塊預覽

新增「產生 3D」與「指定區域範例」，支援環繞、平移、縮放及俯視。指定範例為主世界 X/Z 0～30、全高度。每種方塊先以示意色實心立方體呈現，未加入原版材質與精確模型。詳見 [3D 使用說明](docs/3d-preview.md)。

### 0.4：原版材質與模型

新增本機版本 JAR 選擇／自動尋找，依方塊狀態套用原版 JSON 外形、貼圖、透明與動畫，以及生態域著色。第一次請選擇 Java 1.21.8 的版本 JAR，再開啟指定範例。程式不附帶原版素材。詳見 [材質版使用與限制](docs/textured-preview.md)。

### 0.5：取消固定選區上限

移除水平面積、體積、3D 格數、模型面數與材質總數的應用程式上限。材質過多時自動分組為多個網格。保留維度、四角不自交、座標 X/Z ±30,000,000 與 Y -2048～2047 的格式檢查。仍為一次載入，沒有串流或 LOD，超大範圍可能耗盡記憶體，不能保證任意範圍都能完成。

### 0.6：Create 遊戲擷取原型

新增 Forge 1.20.1 客戶端擷取模組、內嵌模型／材質的 `.shadowbox` 匯入、逐幀動作錄製，以及模組／資源包疊加。完整操作與支援邊界見 [Create 擷取說明](docs/create-capture.md)。此版本不代表已支援任意模組的所有渲染路徑。

### 0.7：原版 1.21.8 擷取與 60 FPS 目標模式

新增 Forge 1.21.8 擷取模組，使用渲染時鐘取樣並保留實際時間戳。桌面顯示目標／實際取樣率，且只繪製當前記錄幀。此環境目前實測約 14.72 幀／秒，尚未驗證穩定 60 FPS。見 [操作說明](docs/vanilla-1.21.8-capture.md) 與 [驗證記錄](docs/vanilla-1.21.8-validation.md)。

### 選區原況與即時觀測

在主畫面選擇世界存檔，設定四角與高度，按「選區原況」。預覽會顯示整個選區中可讀取的實體、方塊實體和液體，沿用原存檔的數量與位置。地形、實體和箱子使用簡化模型。水及岩漿的箭頭在唯讀預覽中按存檔液位估算。

（歷史紀錄：0.8～0.13 曾有「開始本機推算」按鈕，在桌面直接推算村民、生物與水／岩漿。`recorded-only` 分支起已經移除，改成播放伺服器錄製，見 [錄製版分支](docs/recorded-only.md)。）

也可接上 [Minecraft 即時觀測](docs/world-observation.md)，由 Minecraft 1.21.8 Forge 專用伺服器執行世界副本，桌面定時更新選區中的實體、方塊實體和實際液體流向。原世界存檔維持唯讀。原有 `.shadowbox` 可繼續用「開啟遊戲擷取檔」查看附材質的場景。

即時預覽在兩個 Forge 取樣位置之間平滑移動，可跟拍村民並查看最新取樣的活動數。地形底圖以原存檔為準，紅石和機械造成的一般方塊變化，以及其他生物骨架與箱蓋等遊戲端動畫仍待接入。

### 0.8／0.8.1：本機推算的站立與碰撞修正

修正「本機推算時村民不動」。舊版把空氣以外幾乎所有方塊都當作整格實心，生物又只能站在整格方塊上，所以站在**土徑、耕地、地毯、下半磚**上的村民或動物，每次選路都判定為「起點不能站」，結果永遠停在原地；花、火把、鐵軌、告示牌和農作物也被當成牆。

`src/Shadowbox.Core/BlockCollision.cs` 按方塊狀態給出近似原版的碰撞高度（地毯 1/16、土徑 15/16、下半磚 1/2、箱子 14/16、床 9/16、雪層、柵欄／牆 1.5，門、活板門、柵欄門分開／關）。`LocalSimulation` 改用實際腳底高度：走上 ≤0.6 格的台階、跳上 ≤1.25 格、下落 ≤3 格，並檢查跨越邊緣時的頭部空間。原版村民可以開木門，此處尚未模擬，關上的門會擋路。腳下一格的淺水可以涉水行走（村民存放池、水流），頭部那格有液體或是岩漿則不能進入。液體流動規則未改。

桌面狀態列會顯示附近「無法起步」和「被圍住」（例如交易所 1×1 隔間）的數量，滑鼠停在狀態列上可看到前 12 隻的座標和所在／腳下方塊，方便在真實世界中找出還不能動的原因。

驗證：

```sh
dotnet run --project tests/Shadowbox.SimulationTests
dotnet run --project tests/Shadowbox.FixtureWorld -- /tmp/shadowbox-fixture      # 產生村民站在土徑上的小世界
godot --headless --path viewer res://tests/SavedContentsSmoke.tscn -- /tmp/shadowbox-fixture --local
```

錄製桌面實測影片（Linux，需要 Xvfb；客戶端 JAR 可用 `-` 略過材質）：

```sh
dotnet run --project tests/Shadowbox.FixtureWorld -- --village /tmp/shadowbox-village   # 32×32 測試村莊：土徑、地毯、耕地、半磚、圍欄、1×1 交易格
Xvfb :97 -screen 0 1280x800x24 &
DISPLAY=:97 godot --path viewer --rendering-driver opengl3 --resolution 1280x800 --write-movie /tmp/demo.avi --fixed-fps 30 \
  res://tests/RecordDemo.tscn -- /tmp/shadowbox-village /path/to/1.21.8.jar "說明文字" 0,0,31,31,56,76
```

`RecordDemo` 操作真實介面：開啟選區原況 → 開始本機推算並環繞 → 跟拍兩位村民 → 俯視，每秒輸出一次狀態列。（歷史紀錄：本機推算已在 `recorded-only` 分支移除。）

### 0.9：方塊與村民渲染修正

- **地表漏畫**：地表判斷改為依方塊模型是否完整遮擋鄰面（`SavedTerrain.SetOccluders`）。花、火把、地毯、告示牌、半磚等不再把下方或旁邊的方塊藏起來，不會再出現深色方格或看穿地面。
- **灰色方塊**：只有原版靠方塊實體渲染器繪製的方塊（箱子、床、告示牌、旗幟、頭顱、界伏盒、飾紋陶罐）會從地形網格移出；漏斗、熔爐、木桶、投擲器、講台、營火等恢復用一般方塊模型繪製。
- **方塊實體模型**：箱子（單／雙、陷阱箱、終界箱）、床、告示牌（站立／掛牆）依原版模型幾何和客戶端材質繪製；旗幟、頭顱、懸掛式告示牌、界伏盒以原版尺寸的單色形狀近似。
- **村民**：依原版 `VillagerModel` 重建頭、鼻、身體、長袍、交叉手臂、帽子層與腿；材質按存檔 `VillagerData` 疊合基底皮膚、生態域服裝、職業服裝和等級徽章。選區原況一開啟就用村民模型，不必先開始推算。

`viewer/tests/Snapshot.tscn` 可從固定座標拍下選區原況，方便比較渲染修改前後：

```sh
DISPLAY=:97 godot --path viewer --rendering-driver opengl3 --resolution 1280x800 res://tests/Snapshot.tscn -- \
  <世界> <客戶端 JAR> minX,minZ,maxX,maxZ[,minY,maxY] <輸出資料夾> 名稱=x,y,z,yaw度,pitch度,距離 ...
```

### 機器回放（原版逐 tick 記錄）

Shadowbox 本身尚未推算紅石、活塞與 TNT。機器動作改由原版伺服器跑**世界副本**記錄，再在選區原況中回放：

1. 準備只含機器附近區域檔的世界副本，啟動 1.21.8 伺服器（`enable-rcon=true`、`pause-when-empty-seconds=-1`，否則無人在線 60 秒後伺服器會暫停），`/tick freeze`、`/forceload` 機器區塊。
2. `SHADOWBOX_RCON_PASSWORD=… dotnet run --project tools/Shadowbox.MachineRecorder -- <副本> minX,minY,minZ,maxX,maxY,maxZ out.jsonl "wait:60;note:開機;cmd:setblock …;wait:600;note:關機;cmd:setblock …;wait:240"`：每 tick `tick step 1` → `save-all flush` → 讀區塊，只寫方塊變化與實體（TNT、掉落物）。
3. `viewer/scripts/MachineReplay.cs` 以 8×8×8 區段增量重建機器網格（材質共用），TNT 依原版閃白與膨脹、掉落物、爆炸閃光，並支援剖面；`viewer/tests/ReplayDemo.tscn` 為錄影腳本。

實測（使用者存檔河邊 TNT 刷石機，900 tick）：記錄檔 gzip 後 99 KB；伺服器錄製峰值約 600 MB；回放平均每次區段重建 9.4 ms、Shadowbox 錄影程序峰值約 1 GB（軟體渲染）。

### 方法三：伺服器端錄製與 Epic Fight 假人演示

新增 `capture/recorder-1.20.1`（Shadowbox Recorder，Forge 1.20.1 伺服器模組）。它在伺服器內部逐 tick 記錄選區內的方塊、實體和假人，資料直接從記憶體讀取，不必存檔，也不用登入遊戲。伺服器資料夾放一個 `shadowbox-recorder.properties`，啟動後就會自動生成假人並錄製。假人隨機拿一把 Epic Fight 武器，依該武器真正的動畫演示待機、兩輪連擊和衝刺攻擊，錄完自動關機。

Shadowbox 選區原況新增「播放假人錄製」：用錄到的骨骼矩陣蒙皮 Epic Fight 的人物模型並畫出武器，放在選區中一塊夠大的平地上循環演示。需要在「模組／資源包」加入 Epic Fight JAR，程式不附帶模組素材。

也支援 Epic Fight 附加模組 **Nightfall**：設定 `weapon=random:efn` 時，伺服器會從 Nightfall 的武器中隨機挑一把。假人按攻擊鍵後，由 Nightfall 自己的招式樹（Invincible Lib）決定出哪一招。Shadowbox 用 Nightfall 的 item skin 3D 網格畫出武器，播放時要在「模組／資源包」另外加入 Nightfall JAR。詳見 [方法三說明](docs/bot-recorder.md)。

## 天氣控制與機器開關

3D 預覽視窗可以隨時切換天氣（晴天、下雨、雷雨、下雪）和強度，雨雪用客戶端自己的貼圖，照遊戲的方式畫在鏡頭周圍，屋簷下不會下雨。「加入機器錄製」把錄好的機器放進選區原況，每台機器有自己的開關：一次錄製自動切成啟動、循環、關機三段，活塞、TNT、爆炸、煙霧都照遊戲的畫法重播。詳見 [天氣控制與機器開關](docs/weather-and-machine-switch.md)。

## 光影（2026-12-15，`lighting` 分支）

3D 預覽視窗多了一列「時間」和「光影」：日夜照遊戲的 24,000 tick 轉（開啟時是存檔當時的時間，可以跳到日出／中午／日落／午夜、拖曳或讓時間流動），天空有漸層、日落光暈、客戶端的太陽、月相和星星。方塊、生物、箱子和液體的明暗直接用存檔裡每一格記下的天空光和方塊光，照遊戲的光照表換算，晚上火把旁邊亮、洞穴暗。「光影」可選原版、柔和、暖色夜晚、不套用光照（和以前一樣）。不加陰影貼圖或即時光源，切換只改幾個共用參數。詳見 [光影](docs/lighting.md)。

## 高品質光影（2026-12-15，`shaders` 分支）

「光影」選單多了「高品質」和「高品質・電影感」，旁邊的「光影效果 ▼」可以展開六個開關：太陽和月亮的陰影（品質低／中／高）、樹葉和花草隨風擺動（下雨時擺更大）、水面波紋和天空反光、發光物的泛光、天空的光束、隨時間變濃淡的薄霧。效果疊在原本的存檔光值上：屋內和洞穴不會被陰影弄暗，火把旁邊仍然亮。預設仍是「原版」，原版看起來和以前完全一樣；開關可以用在任何有光照的風格上。切換只改參數和在固定的幾個著色器版本間切換，不重建場景；改過開關時風格名稱變成「高品質・自訂」這樣，程式會記得上次的選擇。原版的速度和記憶體和以前一樣。高品質建議有獨立顯示卡（內建顯示晶片沒測過）：在沒有顯示卡的測試機上跑完一整天，FPS 約剩原版的一半到三分之二、記憶體多約 80～150 MB（最大選區最高 931 MB）；偵測到軟體繪圖或內建顯示晶片時，「光影效果」旁會寫「可能很慢」。遠處沒有陰影，拉近鏡頭會更清楚。詳見 [高品質光影](docs/shaders.md)。

## 記憶體用量修正（2026-12-08）

選區原況長時間開著會佔 2～3 GB。原因有兩個：每張方塊材質各自建一個著色器（幾百份內容相同），以及載入後留下的 .NET 垃圾沒有回收。現在全部方塊材質共用 4 個著色器，場景建好和關閉後各回收一次；地形網格也不再存用不到的法線。在沒有顯示卡的測試機上，300 區塊全高度的選區由 3.5 GB 以上降到靜態 737 MB、機器運轉中約 820 MB、本機推算中 880～1,030 MB。細節和還沒做的部分見 `docs/design.md` 第 7.5 節；量測用 `viewer/tests/MemoryProbe.tscn`。

程式內可以直接看記憶體用量：主畫面標題下方和 3D 預覽視窗「天氣」那一列的右邊都有「記憶體 N MB」，每秒更新，超過 1 GB 會變色。滑鼠停在上面會列出 .NET、Godot 引擎、網格和貼圖各佔多少；點一下會立刻回收不用的記憶體。

## 錄製版分支

`recorded-only` 分支執行時不做任何推算：生物和液體的活動由真正的 Minecraft 伺服器錄下（Shadowbox 觀測模組 0.3.0，`shadowbox-recording.jsonl.gz`），進入選區後自動播放；機器照舊用真實遊戲的錄製。詳見 [錄製版分支](docs/recorded-only.md)。

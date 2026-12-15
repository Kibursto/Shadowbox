# Shadowbox

**把你住過的 Minecraft 基地保存下來，不用開遊戲也能回去看看。**

*A memory viewer for Minecraft Java worlds: keep the base you lived in and revisit it without launching the game. The UI and docs are in Traditional Chinese.*

![日落時的基地（高品質光影）](docs/images/screenshot-sunset.jpg)

> 非官方工具，與 Mojang Studios 或 Microsoft 無關。程式不附帶任何 Minecraft 素材，材質是從你自己電腦上的遊戲讀出來的。

## 這是什麼

一個生存世界玩久了，會留下很多東西：蓋了幾個月的房子、裝滿戰利品的箱子、交易所裡的村民、河邊一直在跑的刷石機。不再玩之後，這些通常就跟著存檔一起躺在硬碟裡。

Shadowbox 是一個獨立的桌面程式。它讀你的世界存檔，把你選的範圍畫成 3D，讓你在遊戲外面隨時回去看看：

- **原樣重現**：地形、箱子、告示牌、床、旗幟、村民（職業和等級的外觀）、寵物、動物、掉落物、礦車、盔甲架，數量和位置都照存檔。
- **讓基地動起來**：生物走動、水和岩漿的流動、機器的運轉，都是**真正的 Minecraft 伺服器錄下來的**，在 Shadowbox 裡循環播放。Shadowbox 本身不模擬遊戲規則，所以看到的就是原本的世界會發生的事。
- **天氣和時間**：隨時切換晴天、下雨、雷雨、下雪；日夜照遊戲的時間轉，一打開就是你離開世界時的那個時刻。
- **光影**：方塊和生物的明暗用存檔裡記下的光照，晚上火把旁邊亮、洞穴暗。另有選用的「高品質光影」：陰影、植物擺動、水面反光、泛光、光束和薄霧。
- **存檔全程唯讀**：Shadowbox 不會修改你的世界。

它不是 Minecraft 的替代品：不能挖、不能放方塊，也不會自己模擬紅石或生物 AI。想要的動態，用真實的遊戲錄一次，之後就能一直重播。

![夜晚的基地：火把、燈籠和星空](docs/images/screenshot-night.jpg)

## 下載

到本頁右邊的 **[Releases](../../releases)** 下載最新的 `Shadowbox-Windows-x64-<版本>.zip`。

**需要：**

- Windows 10／11 64 位元。不需要另外安裝 Godot 或 .NET。
- 你的 Minecraft Java 版世界存檔（目前以 1.21.8 為主，1.18 以後的區塊格式都能讀）。
- 同一台電腦上裝過 Minecraft Java 1.21.8：Shadowbox 用它的客戶端 JAR 畫出原版材質。沒有的話也能看，只是方塊會變成簡化的色塊。
- 記憶體：一般的選區約 600～900 MB。「高品質光影」建議有獨立顯示卡。

## 快速開始

1. **解壓縮**：把整個 ZIP 解開，雙擊 `Shadowbox.exe`（同一個資料夾裡的 `.pck` 和 `data_…` 要留著）。
2. **關掉遊戲裡的這個世界**。世界是 ZIP 的話先解壓縮。
3. **選世界**：按「選擇資料夾」，選裡面有 `level.dat` 的那一層，通常是 `%APPDATA%\.minecraft\saves\<世界名稱>`。
4. **選客戶端 JAR**：在「Minecraft 資源」按「選擇版本 JAR」，選 `%APPDATA%\.minecraft\versions\1.21.8\1.21.8.jar`（找得到的話會自動填好）。
5. **選範圍**：按「以玩家最後位置為中心」或「以世界出生點為中心」，設定半徑（預設 64 格）；也可以自己輸入四個角的 X、Z。右邊會顯示區塊數和大約要用多少記憶體。
6. **按「選區原況」**，回到你的基地。

### 在 3D 視窗裡

| 操作 | 按鍵 |
|---|---|
| 旋轉 | 左鍵或右鍵拖曳 |
| 平移 | 中鍵拖曳 |
| 縮放 | 滾輪 |
| 移動／升降 | WASD／空白鍵、Shift（或 E、Q） |
| 收起工具列 | Tab 或 F1 |

- **天氣**：晴天、下雨、雷雨、下雪，可以調強度，約 5 秒漸變。
- **時間**：日出／中午／日落／午夜按鈕、00:00～24:00 滑桿、「時間流動」和速度（一天 20 分鐘、2 分鐘或 20 秒）。
- **光影**：原版、柔和、暖色夜晚、高品質、高品質・電影感、不套用光照。
- **光影效果 ▼**：陰影（品質低／中／高）、植物擺動、水面、泛光、光束、薄霧，可以各自開關。程式會記住你上次的選擇。
- **播放伺服器錄製**：世界資料夾裡有錄製檔時，生物和液體會自動動起來。
- **加入機器錄製**：把錄好的機器放進來，每台都有自己的開關。
- **跟拍村民**：鏡頭跟著一位村民走。

## 讓基地動起來：錄製

Shadowbox 用的動態都來自真實的遊戲，各有一份說明：

| 想看到的 | 怎麼錄 | 說明 |
|---|---|---|
| 生物走動、水和岩漿流動 | 用附帶的觀測模組在 Forge 1.21.8 伺服器上跑一份世界副本，錄 5 分鐘 | [錄製版](docs/recorded-only.md) |
| 機器運轉（刷石機、TNT 複製機…） | 原版伺服器逐 tick 記錄，錄成「啟動、循環、關機」三段 | [天氣與機器開關](docs/weather-and-machine-switch.md) |
| 模組動畫（Create、Epic Fight） | 遊戲內擷取或伺服器端錄製 | [Create 擷取](docs/create-capture.md)、[方法三](docs/bot-recorder.md) |

錄製只需要做一次，用的是你存檔的**副本**，原本的世界不會被動到。第一次啟動 Minecraft 伺服器時，要你自己同意 Minecraft EULA。

## 目前的限制

- 一般方塊的變化（開門、農作物長大、紅石燈）還沒有錄製，地形照存檔的樣子。
- 錄製會循環播放（預設 5 分鐘），不是無限長的新內容。
- 光照是存檔當時的光值；陰影只在鏡頭附近一定距離內。
- 只在沒有顯示卡（軟體繪圖）的機器上量過效能；內建顯示晶片和獨立顯示卡還沒實測。
- 介面和文件目前只有繁體中文。

## 從原始碼建置

需要 .NET 8 SDK、Godot 4.7.2 .NET 版和相同版本的匯出模板。

```sh
dotnet build viewer/Shadowbox.Viewer.sln
godot --headless --path viewer --editor --import --quit
mkdir -p dist/Shadowbox-Windows-x64
godot --headless --path viewer --export-release "Windows Desktop"
tools/package-windows.sh dist/Shadowbox-Windows-x64 dist/Shadowbox-Windows-x64-<版本>.zip
```

測試：

```sh
python3 tests/smoke.py
dotnet run --project tests/Shadowbox.LightingTests
dotnet run --project tests/Shadowbox.AreaTests
dotnet run --project tests/Shadowbox.RecordingTests
dotnet run --project tests/Shadowbox.MachineTests
```

更多建置細節見 [desktop-test.md](docs/desktop-test.md)。

## 專案結構

| 路徑 | 內容 |
|---|---|
| `src/Shadowbox.Core/` | 讀存檔、選區、錄製檔、光照計算（C# 類別庫） |
| `src/Shadowbox.Cli/` | 命令列工具：盤點世界資訊和檔案 |
| `viewer/` | 桌面觀看器（Godot 4.7 .NET） |
| `capture/` | Forge 模組：遊戲內擷取、伺服器端觀測和錄製 |
| `tools/` | 機器錄製器、觀測準備腳本、打包腳本 |
| `tests/` | 單元測試和測試用世界產生器 |
| `docs/` | 設計文件和各功能說明 |

## 文件

- [設計文件](docs/design.md)：目標、里程碑和架構
- [光影](docs/lighting.md)、[高品質光影](docs/shaders.md)
- [錄製版](docs/recorded-only.md)、[天氣與機器開關](docs/weather-and-machine-switch.md)
- [四角選區](docs/area-selection.md)、[即時觀測](docs/world-observation.md)
- [開發紀錄](docs/development-log.md)：各版本的歷史

## 授權

程式碼以 [MIT](LICENSE) 授權。Minecraft 是 Mojang Studios 的商標；本專案不附帶也不散布任何 Mojang 的素材或程式碼。

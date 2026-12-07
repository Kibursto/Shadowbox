# Minecraft 1.21.8 原版內容擷取（60 FPS 目標模式）

使用 Minecraft Java **1.21.8 + Forge 58.1.26**，只安裝 `shadowbox-capture-1.21.8-0.2.3.jar` 即可，不需要 Create。需要 Java 21；一般啟動器會為此遊戲版本提供適用的 Java。Forge 官方下載：https://files.minecraftforge.net/net/minecraftforge/forge/index_1.21.8.html

這是客戶端模組。請移除同一遊戲實例中的舊版 Shadowbox 1.20.1 JAR；不要同時載入兩版。原有 1.21.8 世界不用降版。

## 操作

1. 將 JAR 放入 1.21.8 Forge 遊戲實例的 `mods`。
2. 啟動並進入測試世界，先用小選區放置牛、村民、箱子、床、旗幟，並讓水、熔岩各自流過高低落差。
3. 設定四角與高度（例子位於 X/Z 0～30，玩家須在附近）：

   ```text
   /shadowbox corner 1 0 30
   /shadowbox corner 2 30 30
   /shadowbox corner 3 30 0
   /shadowbox corner 4 0 0
   /shadowbox height all
   ```

   `/shadowbox corner 1` 可使用腳下座標；自訂高度如 `/shadowbox height 60 100`。
4. 靜態測試用 `/shadowbox capture`。60 FPS 目標錄製用：

   ```text
   /shadowbox animate
   ```

   預設收集 **120 幀、目標 60 FPS**；達到目標時約為 2 秒。可明確指定 `/shadowbox animatefps 60 60`（60 幀、目標 60 FPS）或 `/shadowbox animatefps 120 60`。第一個數字是總幀數，第二個才是 FPS。
5. 等保存成功，在遊戲實例 `shadowbox-captures` 資料夾找到 `.shadowbox`。
6. 桌面版按「開啟遊戲擷取檔」，再按「播放／暫停擷取動畫」。0.7 桌面版會顯示目標與實際取樣率。

`/shadowbox cancel` 取消未完成錄製。仍保留舊的 `/shadowbox animate <幀數> <間隔 ticks>` 指令，**那是按遊戲 tick 取樣，不是 60 FPS 模式**。

## 60 FPS 的含義與限制

- 60 FPS 模式使用渲染時鐘取樣，生物位置使用畫面內插值，材質 PNG 編碼後立即寫入磁碟暫存，避免累積整段動畫的圖片資料。
- 60 FPS 是目標，不是硬體保證。每次仍需擷取模型及 GPU 材質；大選區或較慢硬體可能達不到。程式保存每幀實際時間，桌面按真實時間播放，不把較慢錄影強行加速成 60 FPS。
- 報告中的「實際幀／秒」是模型取樣率，不是桌面視窗的刷新率。桌面能以 60 Hz 顯示，也不代表已取得每秒 60 個不同姿勢。
- Minecraft 的遊戲邏輯與部分材質動畫按 tick 更新，不會因為設定 60 FPS 就多出遊戲本身沒有的流體模擬步驟。
- 僅記錄已載入區塊、實體及目前渲染器可輸出的內容。仍不支援粒子、任意自訂 shader／直接 GPU 模組繪製路徑及自訂維度；輸出是錄影片段，不是桌面端的遊戲模擬。
- 0.2.2 將模型資料暫存到系統暫存目錄，保存時串流寫入 `.shadowbox`；成功、取消或一般錯誤時會刪除暫存。請預留磁碟空間。
- 選區不設固定面積上限，但錄製仍受記憶體與硬體速度限制。單幀幾何仍佔用記憶體；偵測剩餘空間不足會先請求 Java 回收不再使用的資料，再檢查一次；若仍不足便中止擷取並提示。回收可能造成短暫停頓，並不保證能回收足夠記憶體。桌面匯入格式目前要求單一 GLB 小於 2 GiB。建議第一輪用小範圍檢查外觀與實際取樣率。

## 開發

`capture/forge-1.21.8` 使用官方 Forge MDK、Java 21、ForgeGradle 7。一般 `gradlew build` 不包含測試世界程式；`gradlew runClient -PcaptureSmoke` 會建立獨立平坦世界並測試 60 FPS 目標擷取。測試不讀寫使用者提供的世界。

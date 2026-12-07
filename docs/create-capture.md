# Create 遊戲內擷取原型（桌面版 0.6）

目標環境：Minecraft Java 1.20.1、Forge 47.1.3 以上、`create-1.20.1-6.0.8.jar`。開發測試使用 Forge 47.4.0、Create 6.0.8、內附 Flywheel 1.0.5。不是 Fabric／NeoForge 發行包。

## 安裝與測試

1. 解壓桌面 ZIP，執行 `Shadowbox.exe`。保留同目錄的 PCK 和 runtime 資料夾。
2. 將附帶的 `shadowbox-capture-1.20.1-0.1.0.jar` 放進 **1.20.1 Forge 客戶端**的 `mods` 資料夾，與 Create 一起啟動。伺服器不需要安裝擷取器。
3. 在遊戲中輸入 `/flywheel backend` 查看原設定，再輸入 `/flywheel backend flywheel:off`，讓 Create 使用一般渲染器。擷取完成後可設回原值；使用預設設定者可輸入 `/flywheel backend DEFAULT`。
4. 在遊戲中設定四角（順時針或逆時針）：

   ```text
   /shadowbox corner 1 0 30
   /shadowbox corner 2 30 30
   /shadowbox corner 3 30 0
   /shadowbox corner 4 0 0
   /shadowbox height all
   /shadowbox capture
   ```

   `/shadowbox corner 1` 不加 X/Z 時使用玩家腳下座標。自訂高度例如 `/shadowbox height 60 100`，上下限都包含。
5. 檔案存到此遊戲實例的 `shadowbox-captures` 資料夾。桌面程式按「開啟遊戲擷取檔」選取 `.shadowbox`，不需要再挑 Minecraft JAR。

## 動畫錄製

`/shadowbox animate 12 2` 錄製 12 幀，每次擷取後至少等待 2 個遊戲 tick，再擷取下一幀。桌面按「播放／暫停擷取動畫」循環播放。可用 `/shadowbox cancel` 取消尚未完成的錄製。

每一幀保存實際渲染器輸出的模型和當時 GPU 材質，因此可以記錄液體紋理、機械轉動、生物姿勢與形變，不要求每幀模型的頂點數相同。這是有限長度的錄影，不會在桌面重新執行紅石、流體或模組邏輯。播放按照設定間隔；較大的擷取可能停頓、跳過中間動作，循環尾端可能不連續。動畫幀數 2～120、間隔 1～200 ticks。

## 已實作與限制

- 遊戲端呼叫方塊模型、液體、方塊實體及實體的 Minecraft 渲染器，保存幾何、UV、頂點顏色與內嵌材質。
- 靜態／逐幀擷取不修改世界；測試程式另外建立自己的測試世界。
- 四角選區沒有固定面積上限。但只能擷取客戶端目前已載入的區塊與實體，部分渲染器仍有距離限制。未載入區塊會列入警告；大範圍及多幀錄製會消耗大量 RAM 並暫停畫面。
- 目前只接受主世界、地獄、終界。模組自訂維度尚未接入。
- Flywheel 必須關閉，避免 Create 的一般渲染器跳過已交給 GPU 的模型。
- 直接使用 OpenGL、自訂 shader、粒子和特殊渲染通道的模組，仍可能缺少外觀。光照、陰影、透明混合不保證與遊戲完全相同。
- **這不是「所有模組均已支援」版本。** 每份原型擷取檔均標記部分支援；報告列出警告及各類渲染器實際輸出的頂點數，方便判斷漏畫。
- 原本「讀取存檔 → 產生 3D」仍是 JSON 模型預覽，不能直接執行模組 Java 渲染器。新增「加入模組／資源包」可以讀取標準資源，後加入的資源覆蓋前面的同名資源。

## 開發驗證

- `dotnet run --project tests/Shadowbox.CaptureTests -- /tmp/fixture.shadowbox`：擷取格式及損壞／外部引用拒絕測試。
- `dotnet run --project tests/Shadowbox.AreaTests`：選區、原始實體資料、乘客、UUID 去重、來源檔案不變。
- Godot `res://tests/CaptureSmoke.tscn -- <capture.shadowbox>`：實際匯入網格；有動畫時檢查換幀能切換幾何。
- `capture/forge-1.20.1/gradlew build`：Java 17、Forge 編譯與正式名稱重映射。
- `-PcaptureSmoke -PsmokeLibraries=<directory>` 是獨立開發用的遊戲測試入口，使用本機重映射的 Create／依賴 JAR，建立測試世界、擺放測試物件並擷取。測試程式不納入一般發行包。

Windows 包由 Linux 交叉匯出；Windows 10/11 實機仍需要使用者測試。

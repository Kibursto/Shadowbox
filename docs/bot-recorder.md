# 方法三：伺服器端錄製與假人演示

Shadowbox Recorder（`capture/recorder-1.20.1`）是裝在 **Forge 1.20.1 伺服器**上的錄製模組。它在伺服器內部每 tick 直接從記憶體記錄，不需要存檔再讀檔（方法一 `tools/Shadowbox.MachineRecorder` 的做法），也不用登入遊戲。

本版先做「假人演示」：伺服器生成一個假人，隨機拿一把 Epic Fight 武器，用該武器真正的攻擊動畫演示一輪。之後在 Shadowbox 的選區原況中回放。

## 為什麼是 1.20.1

Epic Fight 只有 1.20.1 Forge 和 1.21.1 NeoForge 版，沒有 1.21.8。如果世界存檔是 1.21.8 這類較新版本，伺服器無法開啟，所以錄製改在 1.20.1 平地測試世界進行。Shadowbox 會在你的選區中找一塊平地，放入假人回放；原世界仍然唯讀。若錄製本來就在選區內的世界副本進行，假人會保留原座標。

## Epic Fight 附加模組：Nightfall（2026-11-28 新增）

`weapon=random:efn` 會從 **EpicFight Nightfall** 的武器中隨機挑一把。也可以寫成 `random:efn,epicfight`，從多個模組中挑選；指定單一武器則寫 `weapon=efn:hf_murasama`。

伺服器 `mods/` 需要放：

| 模組 | 實測版本 |
|---|---|
| EpicFight Nightfall | 3.4.2（`EpicFight Nightfall-3.4.2-all.jar`，內含 GeckoLib 等） |
| Epic Fight - Avalon | 20.12.6.5 |
| Epic Fight - Invincible Lib | 20.14.8.2 |
| Epic Fight 本體 | 20.15.2 |

這些模組都由使用者自備，Shadowbox 不附帶。Nightfall 的授權是 All Rights Reserved。

### 隨機武器池

- 只收模組在 `data/<mod>/capabilities/weapons/` 宣告的武器，或劍類物品。Epic Fight 會給每個物品「空手連擊」，若不篩選，合金錠這類材料也會被選中。
- 排除模組英文語言檔裡沒有名稱的內部物品，例如 `_e` 變體、`arc_tachi`、`flag_bearer`。Nightfall 3.4.2 篩選後剩 22 把。

### 出招方式：招式樹

Nightfall 的招式不在 Epic Fight 的普通連擊表裡，而是用 Invincible Lib 的**招式樹**（`ComboBasicAttack`）。這棵樹依按鍵、地面或空中等條件決定下一招。

- 假人呼叫 `ComboBasicAttack.executeOnServer(玩家, KEY_1)` 來「按攻擊鍵」，約每秒三下。這和玩家按鍵封包到達伺服器時走的是同一個入口，所以每一招都由 Nightfall 自己決定。
- 腳本：待機，攻擊鍵 ×5 打兩輪；如果樹上有第二攻擊鍵，就再按 3 下。
- 實測結果：
  - 高頻村雨：`x → xx → xxx → xxxx`
  - 閻魔刀：`slasher 1 → 2 → 3`
  - 傩面偃月：`falchion_auto 1 → 2 → 3`
- 假人每 tick 依序執行 Epic Fight 的實體 tick 和原版 `travel()`，也就是重力與碰撞。沒有 `travel()` 時，假人永遠不算著地，招式樹會一直出空中招式，而且被挑空後會停在半空中。
- 沒有招式樹的武器（例如赤月），照舊使用 Epic Fight 的連擊表。

### 招式清單（`demo=moves`）

`demo=moves` 會讓假人依序演示一整份招式清單。每一段開始前，假人會回到起點，招式樹也會重置：

| 段落 | 按鍵與狀態 |
|---|---|
| 普攻 | X ×4 |
| Y 技 | Y |
| X → Y | X、Y |
| X → X → Y | X、X、Y |
| 跑步中 X／Y | 跑步狀態下按 X 或 Y |
| 跳起 · 空中 X×3／Y | 跳起後按 X ×3 或 Y |
| X+Y 同按 | 只在樹上有這個分支時演示 |
| 特殊技能 2 | Invincible 的第四個按鍵；樹上有這個分支時才演示 |
| 特殊技能 2 → 擋下攻擊 → X | 樹上有「狀態效果」條件時演示（見下方 Crescent Moon） |

- 每段開始前，假人補滿耐力、技能層數至少 1、招式冷卻歸零，等同玩家已經儲好資源。耐力、層數這類條件因此不會擋住招式。
- 若招式樹有冷卻條件（例如 Crescent Moon 的領域技冷卻 30 秒），Y 技只在清單最後演示一次，和玩家實際能用的次數相同。
- 跳起後下一 tick 就按鍵，這時假人仍在上升。Invincible 的 `JumpCondition` 要求上升速度大於 0.05，下落中不算。
- 隨機武器時，只從有 Y 技分支的招式樹武器中挑選。
- 高頻村雨實測打出 `x→xx→xxx→xxxx`、`y`、`xy`、`xxy`、`air_x→air_xx`、`air_y`。
- 有些條件要讀客戶端的按鍵，例如方向鍵、蹲下鍵、雙擊衝刺（`DoubleTapSprintCondition`、`EFNSprintKeyCondition`），假人觸發不了。只檢查伺服器狀態的條件則可以觸發，例如 `EFNSprintingCondition`、`JumpCondition`、耐力、層數。

#### Crescent Moon（`efn:crescent_moon`，2026-11-28）

| 段落 | 實際打出 |
|---|---|
| 普攻 X×4 | `falchion_auto1 → auto2 → auto3 → auto1` |
| 跑步中 X | `falchion_dash` |
| 跳起 · 空中 X | `falchion_airslash`（落地後接回地面普攻） |
| 特殊技能 2 | `falchion_strike`（帶格擋的衝鋒，耐力 4） |
| 特殊技能 2 → 擋下攻擊 → X | `falchion_strike → falchion_ex2`（霸體橫掃） |
| Y 技 | `falchion_skill`，展開領域；伺服器生成 `efn:guardian` 和 `efn:falchion_skill_area` 實體 |

招架反擊的觸發過程：
- `ex2` 要求玩家身上有 Nightfall 的「連段處決窗口」效果（20 tick）。這個效果只在 `falchion_strike` 的出招或判定階段，成功擋下正面攻擊時才會給。
- 假人在 strike 進行中受到一次來自正前方的攻擊。攻擊經 Forge 的玩家攻擊事件（`ForgeHooks.onPlayerAttack`）送出，傷害來源是 Epic Fight 的 `mobAttack`，攻擊者是一隻沒有加入世界的殭屍，所以不會被錄進錄製檔。
- 是否擋下，由 Nightfall 自己的格擋程式判斷。擋下後，效果由 Nightfall 給出，假人再按 X。
- FakePlayer 預設對所有傷害免疫，Epic Fight 會因此直接跳過；假人只在那一下攻擊的期間取消免疫。
- 另外，`onLivingAttack` 遇到玩家不會發出事件，所以必須用 `onPlayerAttack`。
- `dumpCombos=random:efn` 會把每把武器的招式樹寫到 `shadowbox-recordings/combos.txt`，可用來規劃演示內容。

### 刀光

Shadowbox 依 Epic Fight 的 TrailInfo 重建刀光，計算方式和遊戲相同：

- 時間點讀自動畫的客戶端資料檔 `animations/…/data/<動畫>.json` 裡的 `trail_effects`，包括出現時間、使用的關節和疊加的材質。未寫明的欄位沿用 item skin 的 `trail`。
- 在出現時間內，每次更新都沿刀的起點和終點加一條邊；每條邊存在 `lifetime` tick，整條軌跡往最舊的一端淡出。
- 一個動作可以疊多層刀光，例如村雨 `xx` 有三層。
- 錄製檔記錄了每 tick 的動畫時間 `time`，以及攻擊判定狀態 `atk`。
- 刀光用加法混色近似 Nightfall 的 bloom 刀光；光暈 shader 本身沒有重現。

### 武器外觀：item skin

Nightfall 的武器拿在手上時，由 Avalon 的 `mesh_item` 一類渲染器（`assets/efn/item_skins/*.json`）畫出 Epic Fight 格式的 3D 網格（`animmodels/weapon/*.json`）。這些網格用持有者的同一套骨骼矩陣蒙皮，所以 Shadowbox 直接用錄到的矩陣就能畫出來，不需要多記資料。

- 讀取 `mesh_main`、`mesh` 或 `mesh1_main`，再加上刀鞘 `mesh1_sheath`。雙持時另外讀 `mesh_off` 或 `mesh1_off`。
- 有多種外觀的武器（`mesh1`／`mesh2`，例如閻魔刀出鞘與收鞘、村雨刀身與刀鞘），只畫第一種外觀。
- 抗戰大刀、狂野爪、基薩的刺輪有自己會動的額外關節（`animation_item`），目前固定跟著最近的手部關節，零件不會動。
- 雙持判斷：把同一把武器也放進副手，如果 Epic Fight 的握法因此改變，就保持雙持。錄製檔會記下 `offhand` 和左手工具關節 `tool_l`。

## 錄製內容

- 每 tick 一行 JSON。格式和方法一相同，包含 `frame`、`tick`、`changes`、`entities` 和 `note`，另外多出 `actors`。
- 假人的資料包括位置、所用動畫（例如 `epicfight:biped/combat/tachi_auto1`）、動畫時間、Epic Fight 模型矩陣、20 個關節的最終蒙皮矩陣，以及右手工具關節矩陣。
- Shadowbox 不推算動畫和戰鬥，只用這些矩陣蒙皮 Epic Fight 自己的人物模型，並把武器放在工具關節上。

### 演示流程

腳本為：待機 1.5 秒，連擊打兩輪（約每秒點擊三次，到 Epic Fight 允許下一擊時才接上），然後衝刺攻擊，最後待機。待機使用武器本身的持握動畫，例如太刀的 `hold_tachi`、大劍的 `hold_greatsword`。

### 實作細節

- Epic Fight 在專用伺服器上，只保留武器碰撞需要的關節，待機動畫不保留任何關節。因此錄製模組會為假人用到的動畫，按 Epic Fight 客戶端的載入方式重新載入完整骨骼，所用的是 Epic Fight 自己的解析函式和它 JAR 裡的動畫檔。
- 攻擊時往前踏步的位移，原本由玩家的客戶端計算。假人沒有客戶端，所以改在伺服器套用 Epic Fight 同一段位移程式。

## 使用方式

### 建置模組

需要 JDK 17。Epic Fight JAR 由使用者自備，不會打包：

```sh
cd capture/recorder-1.20.1
mkdir -p libs && cp /path/to/epic-fight-20.15.2-mc1.20.1-forge.jar libs/
./gradlew build          # → build/libs/shadowbox-recorder-1.20.1-0.1.0.jar
```

### 準備伺服器

Forge 1.20.1-47.4.0 伺服器（`installer.jar --installServer`）的 `mods/` 要放入 Epic Fight 和 Shadowbox Recorder。執行前必須由你本人同意 Minecraft EULA。

### 一鍵錄製

在伺服器資料夾放一個 `shadowbox-recorder.properties`。伺服器啟動後會自動錄製，錄完自動關機：

```properties
output=shadowbox-recordings/bot.jsonl
box=-6,-61,-10,6,-56,8      # 記錄方塊的範圍 x1,y1,z1,x2,y2,z2
bot=0.5,-60,6.5             # 假人位置（平地世界地面在 y=-60）
yaw=180                     # 面向北
weapon=random               # 或指定，例如 epicfight:iron_tachi
#seed=7                     # 固定隨機種子可重現同一把武器
stopServer=true
```

也可以在遊戲或主控台用指令操作：`/shadowboxrec start <名稱> <從> <到>`、`/shadowboxrec bot <位置> [武器] [種子]`、`/shadowboxrec note <文字>`、`/shadowboxrec stop`。

### 在 Shadowbox 回放

1. 在主畫面的「模組／資源包」加入 Epic Fight JAR，用來讀取人物模型和武器模型。客戶端 JAR 照常選擇。
2. 開啟選區原況，按「**播放假人錄製**」，選擇 `.jsonl`。
3. Shadowbox 會從選區中央向外，找一條平坦、乾燥、上方有兩格空間的通道，大小足夠容納假人的整段路徑。之後假人會在那裡循環演示，鏡頭也會跟著假人，手動移動視角時停止跟拍。

錄影腳本：`viewer/tests/BotDemo.tscn`。參數依序是世界、客戶端 JAR、Epic Fight JAR、錄製檔、`minX,minZ,maxX,maxZ,minY,maxY`、說明文字、遍數。最後再加一個資料夾參數時，會改為輸出截圖。

## 實測（2026-11-28）

| 項目 | 數據 |
|---|---|
| 伺服器 | Forge 47.4.0 + Epic Fight 20.15.2；平地世界啟動到錄完並關機約 35 秒 |
| 錄製檔 | 137～160 tick 約 350 KB，gzip 後約 60～75 KB |
| 隨機結果 | 鐵匕首、金太刀、石匕首、拳套、金大劍等，皆可錄製與回放 |
| Shadowbox | 使用者真實世界選區 690,-600～760,-540（Y 40～130）；假人自動放在 724,67,-570 |
| 回放成本 | 蒙皮約 1,400 個頂點／幀，CPU 負擔可忽略 |

## 限制

- 只錄假人的身體與武器。刀光、粒子和音效只存在於遊戲畫面，不在伺服器記憶體中，需要另外用客戶端錄製（Create 擷取那條路徑）。
- 目前只有 1.20.1 Forge 版；1.21.1 NeoForge 版尚未製作。
- 需要客戶端按鍵條件的招式（方向技、蹲下蓄力、雙擊衝刺）尚未演示。
- Nightfall 的特效實體（例如 Crescent Moon 的守護者和領域）有錄進 `entities`，但 Shadowbox 還不會畫出來，因為它們是 GeckoLib 模型。
- 粒子、Effekseer 特效（`effeks/`）、GeckoLib 特效實體和全螢幕 shader 只在遊戲客戶端產生，伺服器錄不到；要看到這些，需要實際錄製遊戲客戶端畫面。
- 沒有放置木樁靶子；招架只用一下不留在世界中的攻擊觸發。
- 平地測試世界錄到的方塊不會蓋到你的選區上，只回放假人。
- 皮膚使用客戶端 JAR 的 Steve；披風和盔甲尚未支援。

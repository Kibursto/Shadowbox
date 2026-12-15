# 桌面測試版 0.2

> 歷史紀錄：這一頁寫的是 0.2 版。之後的版本已經有 3D 觀看（「選區原況」）、天氣、光影等功能；現在怎麼用見 README 的「玩家快速開始」。

目標：Windows 10 / 11 x64。此版本（0.2）提供四角選區、自訂高度、區域方塊統計、世界資訊及 JSON 匯出，當時尚未提供 3D 觀看。

## 使用

解壓完整的 Shadowbox-Windows-x64-v0.2.zip，雙擊 Shadowbox.exe。保留同目錄中的 PCK 和 data 目錄；不需要另外安裝 Godot 或 .NET。

世界 ZIP 需先解壓縮。關閉遊戲中的世界，選擇含有 level.dat 的資料夾。選取後輸入四角 X/Z，選擇高度，按「統計選區」；如需整個世界的資訊，按「世界概覽」。詳見 [四角選區說明](area-selection.md)。

報告須儲存到世界資料夾外；程式拒絕經符號連結或接合點匯出。報告含本機路徑，分享時可先檢查內容。

## 驗收

- 正確世界：顯示名稱、版本、最後遊玩日期（本機時區）與檔案分類。
- 不含 level.dat 的資料夾：顯示錯誤，能重新選擇。
- 損毀 level.dat：保留檔案盤點，顯示解析警告。
- 掃描時：按鈕停用，視窗保持回應。
- 匯出到世界外：產生 JSON；匯出到世界內：拒絕。
- 未載入或讀取失敗後：匯出按鈕停用。

## 建置

需要 .NET 8 SDK、Godot 4.7.2 .NET 以及相同版本的 .NET 匯出模板。

```sh
dotnet build viewer/Shadowbox.Viewer.sln
godot --headless --path viewer --editor --import --quit
mkdir -p dist/Shadowbox-Windows-x64
godot --headless --path viewer --export-release "Windows Desktop"
```

匯出後執行 `tools/package-windows.sh dist/Shadowbox-Windows-x64 dist/Shadowbox-Windows-x64-<版本>.zip`：把 README 複製成 `使用說明.md`、把程式提示會指到的文件（`recorded-only.md`、`lighting.md`、`weather-and-machine-switch.md`、`bot-recorder.md`、`world-observation.md`、`area-selection.md`）複製到 `說明文件\`，再壓成 ZIP。錄製檔、觀測模組等附件仍照以前手動放進資料夾。

請檢查匯出日誌中的 ERROR；Godot 有些匯出錯誤仍會回傳 0。輸出必須包含 Shadowbox.exe、Shadowbox.pck、data 目錄中的 managed assemblies 和 .NET runtime。

核心測試：python3 tests/smoke.py。

桌面流程測試（測試資料需使用已驗證的 1.21.8 世界，第二參數為世界外尚不存在的 JSON 路徑）：

```sh
godot --headless --path viewer res://tests/Smoke.tscn -- "/path/to/world" "/tmp/shadowbox-ui-report.json"
```

本次在 Linux 上實際開啟 Godot 視窗檢查繁體中文與版面，並以真實世界通過讀取、匯出、來源資料夾保護與錯誤流程。Windows 套件為交叉匯出；Windows 原生啟動、對話框與顯示縮放仍待使用者實測。

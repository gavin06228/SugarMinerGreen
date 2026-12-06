# SugarMiner Green

全新設計的 Windows Minecraft 啟動器（C# / .NET 10 / WPF / SQLite），採用深綠、亮綠與 Minecraft 像素科技玻璃質感介面。

## 主要功能

- **單一正式版本**：僅發行 **SugarMiner Green**（提供 Windows 安裝版 `.exe` 與免安裝 `.zip`）。
- **品牌與介面**：
  - 2–3 秒品牌淡入啟動動畫（插著綠色吸管的珍珠奶茶 Logo +「正在準備你的 Minecraft 世界……」）。
  - 珍珠奶茶吉祥物支援 **待機 / 下載中 / 啟動遊戲 / 崩潰** 四種狀態動畫。
  - 繁體中文（台灣，預設）、簡體中文、英文即時切換與 SQLite 設定保存。
  - 內建 Minecraft 綠色像素風格桌布與本機圖片匯入，支援模糊與亮度調整。
- **遊戲實例與載入器**：
  - 支援建立、重新命名、複製、匯出 `.zip`、刪除、備份（完整實例／僅世界存檔）與安全還原。
  - 支援 **Vanilla**、**Fabric**、**Forge**、**NeoForge**，以及依官方 GitHub Releases（`Ray-T-r/Minecraft-Forbric-mod-loader`）驗證支援版本的實驗性 **Forbric**。
- **Java 與硬體偵測**：
  - 自動掃描 `JAVA_HOME`、`PATH`、Windows 登錄檔、常見 JDK 目錄與官方啟動器 Runtime；優先依官方 Minecraft 版本中繼資料判斷 Java 需求。
  - 偵測 CPU、RAM、GPU、Windows 版本與磁碟類型（NVMe / SSD / HDD），提供安全 RAM 推薦與手動調整警告；預設效能模式為相容模式。
- **直接啟動與診斷**：
  - 連線 Mojang `version_manifest_v2.json` 下載與 SHA-1 校驗，不需開啟官方啟動器即可直接啟動遊戲、串流即時日誌與分析崩潰原因。
- **帳號、下載中心、衝突偵測與通知**：
  - 支援 **Microsoft 官方 OAuth**（需配置已核准之 Azure App Client ID）、**LittleSkin Yggdrasil**（`authlib-injector`）與 **離線本機測試模式**；使用 Windows **DPAPI** 加密保存憑證，不儲存明文密碼。
  - 整合 **Modrinth API v2** 與 **CurseForge API v1**（需自備官方 API Key），支援 Mods / Shaders / Datapacks / Modpacks、`.mrpack` 匯入、多任務下載佇列（暫停／繼續／取消／重試）。
  - 分級衝突偵測（確定錯誤／疑似衝突）、自動備份策略與保留數量、啟動器更新與回復快照、Windows 通知與勿擾模式。

## 開發與打包指令

需求環境：Windows 10/11 (x64)、.NET 10 SDK

```powershell
# 建置與執行測試
dotnet build SugarMinerGreen.slnx
dotnet test SugarMinerGreen.slnx

# 直接執行啟動器
dotnet run --project src/SugarMinerGreen.App/SugarMinerGreen.App.csproj

# 一鍵執行 Release 測試並產出 EXE 與 ZIP 至 dist\
powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-release.ps1
```

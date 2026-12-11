# AudiConnect V8.0

台灣 Audi 單車管理工具，採 ASP.NET Core 8、原生 HTML/CSS/JavaScript、SQLite 與 Windows WinForms Launcher。此版由 V7.8.4 升版至 V8.0，保留 Full／Lite 高壓縮建置，首頁智慧露營改為狀態卡片，移除重複倒數；保留門鎖限時確認與車輛活動診斷；RS 運動座艙採深色煙燻玻璃效果，「設定空調」改為「傳送設定」；保留 30 秒設定期限。兩個空調頁面的正常啟停按鈕嚴格依 ON／OFF 車端回報顯示，設定在執行中鎖定；保留登入、露營與車輛控制服務。

- [V8.0 版號統一](V80-修正說明.md)
- [V7.8.4 首頁露營狀態簡化](V784-修正說明.md)
- [V7.8.3 門鎖限時確認](V783-修正說明.md)
- [V7.8.2 API Explorer Pro 操作與限制](V782-修正說明.md)
- [完整歷版修正紀錄 CHANGELOG.md](CHANGELOG.md)
- [安裝檔製作說明](安裝檔製作說明.txt)
- [桌面啟動器](docs/Desktop-Launcher.md) · [IIS 本機發佈](docs/IIS.md) · [移植對照](docs/PORTING.md)
- [第三方授權聲明](THIRD_PARTY_NOTICES.md) · [MIT 授權](LICENSE)

## 本機開發與使用

1. 安裝支援 .NET 8 的 Visual Studio（ASP.NET 與網頁程式開發工作負載）及 .NET 8 SDK。
2. 開啟 `AudiConnect.sln`，設 `AudiConnect.Web` 為啟始專案，選擇 `AudiConnect.Live` 啟動組態，按 F5。
3. 透過 `http://localhost:8080/` 使用。輸入自己的 VIN，按「登入 Audi」，直接在目前視窗的 Audi 官方網頁完成授權，取得 Token 後完成 S-PIN 加密設定。
4. 讀取車況，確認車端時間戳。授權成功不代表所有車況都可取得。

```powershell
dotnet restore AudiConnect.sln
dotnet build AudiConnect.sln
dotnet run --project AudiConnect.Tests
dotnet run --project AudiConnect.Web --launch-profile AudiConnect.Live
```

離線測試可使用 `AudiConnect.Simulation` 啟動組態。Live 與 Simulation 使用同一埠，不要同時啟動；資料分開保存。其餘 C# 離線測試專案及 `scripts/` 回歸測試均保留（除兩個已標為 legacy 的歷史腳本）。

## 建置 Windows 安裝檔

使用 Windows、.NET 8 SDK、Inno Setup 6、完整 portable OpenSSL／LibreSSL curl 發行套件。將 curl 放在 `tools/curl/bin/curl.exe`、`AudiConnect.Web/tools/curl/bin/curl.exe` 或 `C:/tools/curl/bin/curl.exe`，或傳入其根目錄。

```cmd
Build-Setup.cmd "C:\tools\curl" Full
Build-Setup.cmd "C:\tools\curl" Lite
```

輸出路徑：`installer/output/AudiConnect_V8.0_Full_Setup.exe`、`installer/output/AudiConnect_V8.0_Lite_Setup.exe`。未指定第二個參數時預設 Full。Full 內含 Runtime；Lite 不含 Runtime，須先安裝 x64 .NET 8 Desktop Runtime 與 ASP.NET Core Runtime。兩版均保留完整 curl 及應用功能，採 LZMA2 ultra64 固實壓縮。Lite 會檢查標準／登錄的 x64 Runtime 路徑，不會自動安裝 Runtime。Full 保持原安裝識別；Lite 使用獨立安裝識別及目錄，避免切換版本時殘留 Runtime。兩者共用原有使用者資料，請勿同時執行。詳見 [壓縮與發行說明](docs/Release-Packaging.md)。本 ZIP 是完整原始碼及建置工具，不是已編譯安裝檔。

版號統一由根目錄 `VERSION.txt` 管理（格式 `主版.次版` 或 `主版.次版.修訂版`），供 .NET 組件、Launcher 視窗／系統匣及 Inno Setup 讀取。未來升版時仍須同步更新 Web `index.html` 的版號與快取參數及發行文件。重新建置前請移走該模式的 `installer/stage-full` 或 `installer/stage-lite`；同名輸出不覆蓋。

## 設定、安全與資料

- `AudiConnect.Web/appsettings.json` 保留原設定：Live、Auto transport、車輛控制與門鎖控制啟用，實際操作仍受原廠授權與安全檢查限制。需要唯讀時，依原設定停用 `EnableLiveControls`、`EnableLiveAccess` 並重新啟動。
- 不要將本機 Web UI 反向代理或對外開放。原有 loopback、Host、Origin、CSRF、Token、DPAPI 保護不變。不要分享 VIN、Token、S-PIN、回呼網址、資料庫或金鑰。
- 資料保存於網站外的既有資料目錄，更新程式前先停止服務、備份資料；不要覆蓋個人設定或還原過期 refresh token。
- 智慧露營依賴常駐後端及 Audi 雲端，不能用作人員或寵物的無人照護保障；異常時請在車旁或原廠 App 確認實際空調狀態。
- .NET 8 已終止支援（2026-11-10），本版依既有環境保留，不宜公開部署。

## 專案清理範圍

完整 C#、前端、SQLite、安裝建置及現行測試保留。Python 歷史參考資料、暫存／未使用圖片及兩個 legacy 測試另外保存於 `AudiConnect_V768_Archived_Reference.zip`，不需要解壓才能建置 C#。`docs/` 中的早期 Python 說明僅供移植歷史參考，不是目前 C# 安裝指引。原有授權與來源聲明保留在 `LICENSE`、`LICENSES/` 及 `THIRD_PARTY_NOTICES.md`。

本版驗證以離線檢查為主，未執行 .NET 編譯、Windows 安裝檔建置或 Audi 實車操作。

## Audi 官方登入與登出

請使用 `http://localhost:8080/`。登入前可直接編輯 VIN，不同 VIN 會要求確認清除舊車資料，務必先備份。同 VIN 保留資料。官方登入直接於目前視窗進行，完成後透過原有 localhost 回呼返回 AudiConnect，不再使用登入 iframe 或額外彈出視窗。Token 取得後必須完成四位數 S-PIN 的 Windows DPAPI 加密保存才能進入座艙（S-PIN 尚未由 Audi 原廠驗證正確）。已完成登入的既有會話不必每次刷新重新設定；已在運作的露營會話保留控制入口，以免無法停止。此流程未新增伺服器端 PIN 登入驗證，仍為本機 UI 進入條件。

登出沿用原有內嵌 iframe，但隱藏其 OK 及白色頁面；載入後 1.5 秒返回登入畫面，15 秒未收到載入事件則保留同頁登出備援。iframe load 不代表原廠登出成功，不另開子視窗。移除內嵌登入專用回呼 POST；同頁 OAuth 沿用原有 state、PKCE 與瀏覽器 Cookie 驗證，其他 API 仍保留 CSRF 保護。官方登入、Cookie 及 .NET 編譯尚待 Windows 實機驗證。

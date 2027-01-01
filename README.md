# Π Α Ι Α Ν

Windows 11 x64 麥克風混音工具。透過已安裝的 PAEAN 錄音效果（APO）把音效混入麥克風。也可以只在本機錄製 WAV。

## 使用

1. 開啟單檔版 `PAEAN.exe`，選取已啟用效果的麥克風。
2. 在 Windows 錄音機或 Discord 選擇同一支麥克風。
3. 選取音檔並按「播放音效」。勾選「只在本機錄音 WAV」時，混音只寫入本機檔案。

單檔開發版不含可在新電腦安裝的簽署套件。裝置支援、授權、部署與診斷步驟見 [APO 說明](apo/README.md)。

## 開發

使用 PowerShell 在專案根目錄執行。建置腳本使用本機 `%LOCALAPPDATA%\PAEAN-SDK` 的 .NET 10 SDK，以及 `%LOCALAPPDATA%\PAEAN-Tools` 下的 MSVC、Windows SDK 和 WDK。

```powershell
./apo/Build.ps1
./apo/Publish.ps1 -SingleFile
```

單檔版輸出至 `bin/Single-Portable/PAEAN.exe`。如舊版仍在使用，可加上 `-SideBySide`，輸出至 `bin/Single-Portable-Compat/PAEAN.exe`。

建置會執行自我測試與介面啟動測試。單檔發佈另檢查跨程序傳輸及裝置綁定。這些檢查不會驗證真人收音。
